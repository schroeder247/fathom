// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Runtime.CompilerServices;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Fathom.Tests;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>The tree is the YAML.</b> The nesting maps 1:1 — the environment is the configuration root, scopes are its
/// top-level keys, targets the arrays beneath them, variables the OID branches beneath those — and each
/// level is free to state overrides that cascade. Global defaults at the top of the file, scope defaults in
/// the middle, edge-case OID rules at the bottom.
/// </summary>
/// <remarks>
/// Because the configuration's shape <i>is</i> the tree's shape, hot reload is structural: a node changes and its
/// timers re-pace, a node goes and its loops end with it. A flat list of targets joined by name references
/// would break that — the file would no longer be the tree, and something would have to re-resolve the
/// references and diff the result.
/// </remarks>
public class ConfigurationTests
{
    private sealed class Fake(SnmpTarget target) : ISnmpQueryable
    {
        public async IAsyncEnumerable<SnmpVariableSample> GetAsync(
            IReadOnlyList<SnmpObjectReference> objects,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (SnmpObjectReference o in objects)
            {
                await Task.Yield();
                yield return new SnmpVariableSample(o, SnmpValue.From($"from-{target.Name}", null), DateTimeOffset.UtcNow);
            }
        }

        public IAsyncEnumerable<SnmpVariableSample> WalkAsync(
            SnmpObjectReference root, CancellationToken cancellationToken = default) => GetAsync([root], cancellationToken);
    }

    /// <summary>The deployment every test reads, written as JSON because that is what an operator writes.</summary>
    private const string Deployment = """
    {
      "Fathom": {
        "Environments": {
          "lab": {
            "Interval": "00:01:00",
            "Stagger": "00:01:00",
            "Scopes": {
              "dc-a": {
                "Interval": "00:00:30",
                "Stagger": "00:00:08",
                "Targets": {
                  "core-1": {
                    "Address": "10.0.0.1",
                    "Community": "s3cret",
                    "Channel": {
                      "Port": 1161,
                      "Timeout": "00:00:03",
                      "Retries": 4
                    },
                    "Variables": [
                      {
                        "Objects": [ "1.3.6.1.2.1" ]
                      },
                      {
                        "Objects": [ "1.3.6.1.4.1" ],
                        "Interval": "00:00:05"
                      }
                    ]
                  },
                  "10.0.0.2": {
                    "Variables": [
                      {
                        "Objects": [ "ifTable" ]
                      }
                    ]
                  }
                }
              },
              "dc-b": {
                "Targets": {
                  "edge-1": {
                    "Address": "10.9.0.1",
                    "Version": "V1"
                  }
                }
              }
            }
          }
        }
      }
    }
    """;

    private static IConfiguration Config(string json)
        => new ConfigurationBuilder()
            .AddJsonStream(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json)))
            .Build();

    private static IFathomNode Tree(string json = Deployment)
        => FathomConfiguration.Build(Config(json).GetSection("Fathom"), channels: t => new Fake(t))["lab"];   // the one environment the tests describe

    private static string Name(IFathomNode node) => node switch
    {
        FathomContainer c => c.Name,
        SnmpVariableScope v => v.Branch.Name,
        _ => node.GetType().Name,
    };

    // ── the shape ──────────────────────────────────────────────────────────────────────────────────

    /// <summary>Environment → Scopes → Targets → Variables, exactly as the configuration nests them.</summary>
    [Fact]
    public async Task The_configuration_nesting_is_the_tree()
    {
        await using IFathomNode environment = Tree();

        Assert.Equal(["dc-a", "dc-b"], environment.Children.Select(Name));

        IFathomNode dcA = environment.Children[0];
        Assert.Equal(["core-1", "10.0.0.2"], dcA.Children.Select(Name));      // keyed by its address: a named row settles first
        Assert.Equal(["1.3.6.1.2.1", "1.3.6.1.4.1"], dcA.Children[0].Children.Select(Name));
        Assert.Equal(["ifTable"], dcA.Children[1].Children.Select(Name));
    }

    /// <summary>
    /// <b>A scope may hold scopes.</b> A site, a hall, a rack: the tree is as deep as the deployment is, each level's
    /// words cascading to the next, and the nearest level that speaks has the last word.
    /// </summary>
    [Fact]
    public async Task A_scope_inside_a_scope_is_a_level_of_the_tree()
    {
        await using IFathomNode environment = Tree("""
        {
          "Fathom": {
            "Environments": {
              "lab": {
                "Scopes": {
                  "eu": {
                    "Interval": "00:00:30",
                    "Scopes": {
                      "eu-west": {
                        "Stagger": "00:00:02",
                        "Targets": {
                          "10.0.0.1": { }
                        }
                      }
                    }
                  }
                }
              }
            }
          }
        }
        """);

        IFathomNode eu = Assert.Single(environment.Children);
        IFathomNode west = Assert.Single(eu.Children);
        Assert.Equal(("eu", "eu-west"), (Name(eu), Name(west)));
        Assert.Equal(TimeSpan.FromSeconds(30), eu.PollOverrides?.Interval);
        Assert.Equal(TimeSpan.FromSeconds(2), west.PollOverrides?.Stagger);
        Assert.Equal("10.0.0.1", Name(Assert.Single(west.Children)));
    }

    /// <summary>
    /// <b>A scope is named by its path.</b> <c>eu/eu-west</c> is the scope <c>eu-west</c> inside <c>eu</c>, so a deep
    /// tree is written flat, each level once, and composes exactly as the nested form does. A level the path passes
    /// through but nobody declared (<c>apac</c> and <c>apac/sg</c> here) says nothing and costs nothing.
    /// </summary>
    [Fact]
    public async Task A_path_key_composes_the_same_tree_as_the_nesting()
    {
        await using IFathomNode environment = Tree("""
        {
          "Fathom": {
            "Environments": {
              "lab": {
                "Scopes": {
                  "eu": {
                    "Interval": "00:00:30"
                  },
                  "eu/eu-west": {
                    "Stagger": "00:00:02",
                    "Targets": {
                      "10.0.0.1": { }
                    }
                  },
                  "apac/sg/rack-1": {
                    "Targets": {
                      "10.0.1.1": { }
                    }
                  }
                }
              }
            }
          }
        }
        """);

        Assert.Equal(["apac", "eu"], environment.Children.Select(Name));                    // the configuration lists keys in order
        IFathomNode eu = environment.Children[1];
        IFathomNode west = Assert.Single(eu.Children);
        Assert.Equal("eu-west", Name(west));
        Assert.Equal(TimeSpan.FromSeconds(30), eu.PollOverrides?.Interval);
        Assert.Equal(TimeSpan.FromSeconds(2), west.PollOverrides?.Stagger);
        Assert.Equal("10.0.0.1", Name(Assert.Single(west.Children)));

        IFathomNode apac = environment.Children[0];
        Assert.Null(apac.PollOverrides);                                                     // declared by nobody: says nothing
        IFathomNode rack = Assert.Single(Assert.Single(apac.Children).Children);
        Assert.Equal("rack-1", Name(rack));
        Assert.Equal("10.0.1.1", Name(Assert.Single(rack.Children)));
    }

    /// <summary>One path names one scope: written both as a path and nested, it is refused naming both places.</summary>
    [Fact]
    public void A_scope_declared_twice_is_refused_naming_both_places()
    {
        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => Tree("""
        {
          "Fathom": {
            "Environments": {
              "lab": {
                "Scopes": {
                  "eu": {
                    "Scopes": {
                      "eu-west": {}
                    }
                  },
                  "eu/eu-west": {}
                }
              }
            }
          }
        }
        """));

        Assert.Contains("the scope 'eu/eu-west' is already declared at Fathom:Environments:lab:Scopes:eu:Scopes:eu-west", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>A path with an empty segment names no scope, and is refused where it is written.</summary>
    [Theory]
    [InlineData("eu//eu-west")]
    [InlineData("/eu")]
    [InlineData("eu/")]
    public void A_path_with_an_empty_segment_is_refused(string key)
    {
        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => Tree($$"""
        {
          "Fathom": {
            "Environments": {
              "lab": {
                "Scopes": {
                  "{{key}}": {}
                }
              }
            }
          }
        }
        """));

        Assert.Contains($"Fathom:Environments:lab:Scopes:{key}: a scope path is names separated by '/'", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>A small deployment need not invent a scope; a target may sit straight under the root.</summary>
    [Fact]
    public async Task Targets_may_sit_directly_under_the_environment()
    {
        await using IFathomNode environment = Tree("""
        {
          "Fathom": {
            "Environments": {
              "lab": {
                "Targets": {
                  "only-one": {
                    "Address": "10.0.0.1"
                  }
                }
              }
            }
          }
        }
        """);

        Assert.Equal("only-one", Name(Assert.Single(environment.Children)));
    }

    // ── the cascade: global at the top, scope in the middle, OID rules at the bottom ───────────────

    [Fact]
    public async Task Defaults_cascade_from_the_top_of_the_file_to_the_bottom()
    {
        await using IFathomNode environment = Tree();

        Assert.Equal(TimeSpan.FromMinutes(1), environment.PollOverrides?.Interval);           // global
        Assert.Equal(TimeSpan.FromSeconds(30), environment.Children[0].PollOverrides?.Interval); // scope
        Assert.Equal(TimeSpan.FromSeconds(8), environment.Children[0].PollOverrides?.Stagger);

        IFathomNode core1 = environment.Children[0].Children[0];
        Assert.Null(core1.Children[0].PollOverrides);                                        // standard MIB: inherits
        Assert.Equal(TimeSpan.FromSeconds(5), core1.Children[1].PollOverrides?.Interval);     // the enterprise branch
    }

    /// <summary>
    /// <b>Branches union.</b> "Which objects does this device have" is a set-valued question — a device is a
    /// switch <i>and</i> PoE-capable <i>and</i> an edge device, and it has the objects of all three — so a
    /// level adds what it watches to what the levels above watch, and no level has to know what the others
    /// said. A prefix named at more than one level is still one branch and takes the nearest level's words.
    /// </summary>
    [Fact]
    public async Task A_levels_branches_are_added_to_the_ones_above_and_a_repeated_prefix_is_still_one_branch()
    {
        await using IFathomNode environment = Tree("""
        {
          "Fathom": {
            "Environments": {
              "lab": {
                "Variables": [
                  {
                    "Objects": [ "system" ]
                  },
                  {
                    "Objects": [ "ifTable" ],
                    "Interval": "00:01:00"
                  }
                ],
                "Scopes": {
                  "dc-a": {
                    "Targets": {
                      "core-1": {
                        "Address": "10.0.0.1"
                      }
                    }
                  },
                  "dc-b": {
                    "Variables": [
                      {
                        "Objects": [ "ifTable" ],
                        "Interval": "00:00:05"
                      }
                    ],
                    "Targets": {
                      "core-2": {
                        "Address": "10.0.0.2",
                        "Variables": [
                          {
                            "Objects": [ "1.3.6.1.4.1" ]
                          }
                        ]
                      }
                    }
                  }
                }
              }
            }
          }
        }
        """);

        IFathomNode core1 = environment.Children[0].Children[0];                            // dc-a said nothing: the environment's two
        IFathomNode core2 = environment.Children[1].Children[0];                            // dc-b and core-2 each added one

        Assert.Equal(
            ["1.3.6.1.2.1.1", "1.3.6.1.2.1.2.2"],
            core1.Children.Select(branch => ((SnmpVariableScope)branch).Branch.Oid.ToString()));

        // The environment's two, plus core-2's own enterprise branch. dc-b named ifTable again, which re-paced
        // the one branch rather than adding a second.
        Assert.Equal(
            ["1.3.6.1.2.1.1", "1.3.6.1.2.1.2.2", "1.3.6.1.4.1"],
            core2.Children.Select(branch => ((SnmpVariableScope)branch).Branch.Oid.ToString()));
        Assert.Equal(TimeSpan.FromMinutes(1), Branch(core1, "1.3.6.1.2.1.2.2").PollOverrides!.Interval);   // the environment's word
        Assert.Equal(TimeSpan.FromSeconds(5), Branch(core2, "1.3.6.1.2.1.2.2").PollOverrides!.Interval);   // dc-b's, nearer
    }

    /// <summary>The environment may say what everything watches, and it reaches a target in any site.</summary>
    [Fact]
    public async Task The_environments_own_branches_reach_every_target_beneath_it()
    {
        await using IFathomNode environment = Tree("""
        {
          "Fathom": {
            "Environments": {
              "lab": {
                "Variables": [
                  {
                    "Objects": [ "system" ]
                  }
                ],
                "Scopes": {
                  "dc-a": {
                    "Targets": {
                      "core-1": {
                        "Address": "10.0.0.1",
                        "Variables": [
                          {
                            "Objects": [ "ifTable" ]
                          }
                        ]
                      }
                    }
                  }
                }
              }
            }
          }
        }
        """);

        IFathomNode core1 = environment.Children[0].Children[0];

        Assert.Equal(
            ["1.3.6.1.2.1.1", "1.3.6.1.2.1.2.2"],
            core1.Children.Select(branch => ((SnmpVariableScope)branch).Branch.Oid.ToString()));
    }

    private static SnmpVariableScope Branch(IFathomNode target, string oid)
        => target.Children.OfType<SnmpVariableScope>().Single(branch => branch.Branch.Oid.ToString() == oid);

    /// <summary>
    /// The leaf is reachable by navigation and answers for what it covers: a name, its own prefix, or any
    /// object beneath it. The deepest covering branch wins, because its word is the one that applies.
    /// </summary>
    [Fact]
    public async Task A_targets_branches_are_indexed_by_what_they_cover()
    {
        await using var environment = (IFathomEnvironment)Tree();
        IFathomTargetNode core1 = environment.Scopes["dc-a"]["core-1"];

        Assert.Equal(["1.3.6.1.2.1", "1.3.6.1.4.1"], core1.Variables.Select(b => b.Branch.Oid.ToString()));
        Assert.Equal("1.3.6.1.2.1", core1.Variables["ifInOctets.1"].Branch.Oid.ToString());   // an object it covers
        Assert.Equal("1.3.6.1.4.1", core1.Variables["1.3.6.1.4.1.9"].Branch.Oid.ToString()); // an OID beneath it
        Assert.Equal("1.3.6.1.2.1", core1.Variables["mib-2"].Branch.Oid.ToString());          // its own name
        Assert.False(core1.Variables.TryGet("1.3.6.1.5", out _));
        Assert.Throws<KeyNotFoundException>(() => core1.Variables["1.3.6.1.5"]);

        // Reached directly, the leaf is the top: a name resolves there, and the branch polls alone.
        await using FathomMonitor alone = core1.Variables["mib-2"].Observe(new FathomPollPlan(["sysName.0", "1.3.6.1.4.1.9.1"], TimeSpan.FromSeconds(10)));
        Assert.Equal(1, alone.Leaves);
    }

    /// <summary>
    /// The integration point: a `watch` section is the plan behind the one data plane DI hands out, and every
    /// consumer that asks gets the same one — the tree is polled once and multiplexed, never per consumer.
    /// </summary>
    [Fact]
    public async Task A_watch_section_is_one_shared_monitor_for_every_consumer()
    {
        ServiceProvider services = new ServiceCollection()
            .AddFathom(Config("""
            {
              "Fathom": {
                "Environments": {
                  "lab": {
                    "Interval": "00:00:30",
                    "Variables": [
                      {
                        "Objects": [
                          "sysUpTime.0",
                          "ifInOctets.1"
                        ],
                        "Interval": "00:00:05"
                      }
                    ],
                    "Scopes": {
                      "dc-a": {
                        "Targets": {
                          "core-1": {
                            "Address": "10.0.0.1"
                          },
                          "core-2": {
                            "Address": "10.0.0.2"
                          }
                        }
                      }
                    }
                  }
                }
              }
            }
            """).GetSection("Fathom"))
            .BuildServiceProvider();

        await using (services)
        {
            FathomDataPlane first = services.GetRequiredService<FathomDataPlane>();
            FathomDataPlane second = services.GetRequiredService<FathomDataPlane>();

            Assert.Same(first, second);
            Assert.Equal(2, first.Leaves);                                                  // one poll per target, not per consumer
        }
    }

    [Fact]
    public void A_configuration_that_pulls_nothing_says_so_when_the_plane_is_asked_for()
    {
        ServiceProvider services = new ServiceCollection().AddFathom(Config("""
            { "Fathom": { "Environments": { "lab": { "Targets": { "10.0.0.1": { } } } } } }
            """).GetSection("Fathom")).BuildServiceProvider();

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => services.GetRequiredService<FathomDataPlane>());
        Assert.Contains("nothing is polled", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_level_that_says_nothing_has_nothing_to_say()
    {
        await using IFathomNode environment = Tree();

        Assert.Null(environment.Children[1].PollOverrides);                                  // dc-b declared no policy
    }

    [Fact]
    public async Task Samples_say_which_scope_and_target_they_came_from()
    {
        await using IFathomNode environment = Tree();

        // Every target answers, concurrently, so the order is theirs; the provenance is what matters.
        List<SnmpVariableSample> samples = await environment.GetAsync(["1.3.6.1.2.1.1.1.0"]).ToListAsync();

        Assert.Contains(samples, s => s.Target == "core-1" && s.Scope == "dc-a");
        Assert.Contains(samples, s => s.Target == "edge-1" && s.Scope == "dc-b");
    }

    // ── channels: the port and timeout settings per IP ─────────────────────────────────────────────

    [Fact]
    public async Task A_channel_section_carries_the_port_timeout_and_retries()
    {
        SnmpTarget core1 = Targets(Tree())[0];

        Assert.Equal("10.0.0.1", core1.ResolvedEndPoint.Address.ToString());
        Assert.Equal(1161, core1.ResolvedEndPoint.Port);
        Assert.Equal(TimeSpan.FromSeconds(3), core1.Timeout);
        Assert.Equal(4, core1.Retries);
    }

    [Fact]
    public async Task A_target_without_a_channel_section_takes_the_defaults()
    {
        SnmpTarget second = Targets(Tree())[1];

        Assert.Equal(161, second.ResolvedEndPoint.Port);
        Assert.Equal(TimeSpan.FromSeconds(5), second.Timeout);
    }

    [Fact]
    public async Task A_version_is_named_not_numbered()
    {
        await using IFathomNode environment = Tree();
        SnmpTarget edge = FathomConfiguration.Declared(Config(Deployment).GetSection("Fathom")).Single(t => t.Name == "edge-1");

        Assert.Equal(SnmpVersion.V1, edge.Version);
    }

    [Fact]
    public void A_community_from_config_is_protected_immediately()
    {
        SnmpTarget core1 = FathomConfiguration.Declared(Config(Deployment).GetSection("Fathom")).Single(t => t.Name == "core-1");

        Assert.DoesNotContain("s3cret", core1.ToString(), StringComparison.Ordinal);
        Assert.Equal("***", core1.Community.ToString());
    }

    /// <summary>Every target the configuration declares, at whatever depth — what a CLI listing an environment reads.</summary>
    [Fact]
    public void Targets_can_be_enumerated_without_building_the_tree()
    {
        SnmpTarget[] all = [.. FathomConfiguration.Declared(Config(Deployment).GetSection("Fathom"))];

        Assert.Equal(["core-1", "10.0.0.2", "edge-1"], all.Select(t => t.Name));
    }

    // ── variables ──────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task An_oid_prefix_may_be_a_mib_name_and_is_resolved_once()
    {
        await using IFathomNode environment = Tree();

        var branch = (SnmpVariableScope)environment.Children[0].Children[1].Children[0];

        Assert.Equal(Oid.Parse("1.3.6.1.2.1.2.2"), branch.Branch.Oid);
        Assert.True(branch.Branch.IsResolved);
    }

    [Fact]
    public async Task A_target_naming_no_variables_watches_everything()
    {
        await using IFathomNode environment = Tree();

        var whole = (SnmpVariableScope)Assert.Single(environment.Children[1].Children[0].Children);
        Assert.Equal(Oid.Parse("1"), whole.Branch.Oid);                                  // iso: the whole tree, iso.std (LLDP) included
    }

    // ── the empty case ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Absent_configuration_builds_an_empty_environment()
    {
        await using IFathomNode environment = FathomConfiguration.Build(Config("""{ "Fathom": { } }""").GetSection("Fathom"), channels: t => new Fake(t));

        Assert.Empty(environment.Children);
        Assert.Empty(await environment.GetAsync(["1.3.6.1.2.1.1.1.0"]).ToListAsync());
        // The root's monitor is live -- it follows the configuration, so a target added later polls into it -- which is
        // why it is not Empty: it has nothing beneath it NOW.
        await using FathomMonitor monitor = environment.Observe(new FathomPollPlan(["1.3.6.1.2.1.1.1.0"], TimeSpan.FromSeconds(1)));
        Assert.Equal(0, monitor.Leaves);
        Assert.Empty(monitor.Current);
    }

    /// <summary>
    /// <b>A target is keyed by its name, and the key is its address when it states none.</b> The map is what an
    /// administrator reads down — one device per line, by the name they call it — and a device known by its DNS
    /// name, or by nothing but its address, needs no row at all beyond the key.
    /// </summary>
    [Fact]
    public void A_target_is_keyed_by_its_name_and_the_key_is_its_address_when_it_states_none()
    {
        FathomConfiguration bound = FathomConfiguration.Bind(Config("""
            { "Fathom": { "Environments": { "lab": { "Targets": {
                "core-1": { "Address": "10.0.0.1" },
                "10.0.0.2": { },
                "edge-1": { "Community": "edge-ro" } } } } } }
            """).GetSection("Fathom"));

        Dictionary<string, SnmpTarget> targets = FathomConfiguration.Declared(bound).ToDictionary(target => target.Name);

        Assert.Equal(["10.0.0.2", "core-1", "edge-1"], targets.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(new IPEndPoint(IPAddress.Parse("10.0.0.1"), 161), targets["core-1"].EndPoint);
        Assert.Equal(new IPEndPoint(IPAddress.Parse("10.0.0.2"), 161), targets["10.0.0.2"].EndPoint);
        Assert.Equal(new DnsEndPoint("edge-1", 161), targets["edge-1"].EndPoint);                // a host name: resolved, not refused
    }

    [Fact]
    public void A_target_whose_address_does_not_parse_is_an_error_naming_it_by_its_key()
    {
        InvalidOperationException failed = Assert.Throws<InvalidOperationException>(() => FathomConfiguration.Bind(Config("""
            { "Fathom": { "Environments": { "lab": { "Scopes": { "dc-a": { "Targets": { "core-1": { "Address": "10.0.0.1:not-a-port" } } } } } } } }
            """).GetSection("Fathom")));

        Assert.Contains("Environments:lab:Scopes:dc-a:Targets:core-1", failed.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_target_whose_address_does_not_parse_is_an_error_naming_its_scope()
    {
        InvalidOperationException failed = Assert.Throws<InvalidOperationException>(() => Tree("""
        {
          "Fathom": {
            "Environments": {
              "lab": {
                "Scopes": {
                  "dc-a": {
                    "Targets": {
                      "core-1": {
                        "Address": "10.0.0.1:not-a-port",
                        "Community": "public"
                      }
                    }
                  }
                }
              }
            }
          }
        }
        """));

        Assert.Contains("dc-a", failed.Message, StringComparison.Ordinal);
    }

    // ── DI ─────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Add_fathom_registers_the_environment_and_what_it_stands_on()
    {
        // The configuration's root, as a host or a file hands it over: its Fathom section is what binds.
        ServiceProvider services = new ServiceCollection()
            .AddFathom(Config(Deployment))
            .BuildValidated();

        await using (services)
        {
            var root = services.GetRequiredService<IFathomNode>();

            Assert.Equal(2, ((FathomEnvironments)root)["lab"].Children.Count);
            Assert.Same(services.GetRequiredService<SnmpMib>(), services.GetRequiredService<SnmpMib>());
            Assert.Same(services.GetRequiredService<ISnmpExchange>(), services.GetRequiredService<ISnmpExchange>());
        }
    }

    [Fact]
    public async Task A_vendor_mib_configured_in_di_resolves_its_names()
    {
        ServiceProvider services = new ServiceCollection()
            .AddFathom(
                Config("""
                {
                  "Fathom": {
                    "Environments": {
                      "lab": {
                        "Targets": {
                          "10.0.0.1": {
                            "Variables": [
                              {
                                "Objects": [ "acmeFans" ]
                              }
                            ]
                          }
                        }
                      }
                    }
                  }
                }
                """).GetSection("Fathom"),
                mib => mib.With([new MibNode
                {
                    Name = "acmeFans",
                    Oid = Oid.Parse("1.3.6.1.4.1.9999.1"),
                    Module = "ACME-MIB",
                }]))
            .BuildValidated();

        await using (services)
        {
            var environment = services.GetRequiredService<IFathomNode>();
            var branch = (SnmpVariableScope)environment.Children[0].Children[0].Children[0];   // root → lab → the target → its branch

            Assert.Equal(Oid.Parse("1.3.6.1.4.1.9999.1"), branch.Branch.Oid);
        }
    }

    private static SnmpTarget[] Targets(IFathomNode _)
        => [.. FathomConfiguration.Declared(Config(Deployment).GetSection("Fathom"))];
}
