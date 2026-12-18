// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Net.Sockets;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>Every way a device is named, and every way one is picked out.</b> A target is addressed by number, by
/// name, or by neither — swept out of a network or resolved from a service. It is then selected by where it
/// sits, or by what it is. These are the crossings: the modes meeting each other, which is where the order
/// they happen in starts to matter.
/// </summary>
public sealed class TargetingTests
{
    private static ISnmpListener Serve(string name, IPAddress? on = null) => SnmpVariableSet.From(
        [new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString(System.Text.Encoding.ASCII.GetBytes(name)))],
        SnmpMib.Default).Serve(new IPEndPoint(on ?? IPAddress.Loopback, 0));

    private static HostApplicationBuilder Builder(Dictionary<string, string?> configuration)
    {
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Configuration.AddInMemoryCollection(configuration);
        builder.Services.AddFathom();
        return builder;
    }

    // ── addressed by number ────────────────────────────────────────────────────────────────────────

    /// <summary>An address is a literal, and a subnet policy judges it directly.</summary>
    [Fact]
    public async Task A_target_addressed_by_number_is_matched_by_the_network_it_is_in()
    {
        await using ISnmpListener device = Serve("by-number");
        HostApplicationBuilder builder = Builder(new Dictionary<string, string?>
        {
            ["Fathom:Environments:lab:Targets:0:Name"] = "core-1",
            ["Fathom:Environments:lab:Targets:0:Address"] = $"127.0.0.1:{device.EndPoint.Port}",
            ["Fathom:Environments:lab:Targets:0:Community"] = "wrong",
            ["Fathom:Environments:lab:Policies:0"] = "p0",                         // in force where it is assigned
            ["Fathom:Policies:p0:When"] = "In(\"127.0.0.0/8\")",
            ["Fathom:Policies:p0:Set:Community"] = "public",
        });
        using IHost host = builder.Build();
        await host.StartAsync();

        FathomEnvironments environment = host.Services.GetRequiredService<FathomEnvironments>();
        SnmpVariableSet read = await host.Services.GetRequiredService<ISnmpChannelFactory>()
            .Create(environment.Targets["core-1"].Target).ReadAsync(["sysName.0"]);

        Assert.Equal("by-number", read.Get<string>("sysName.0"));                          // "wrong" would have been silence
        await host.StopAsync();
    }

    /// <summary>An IPv6 target is addressed and selected by an IPv6 network, through the same one substrate.</summary>
    [Fact]
    public async Task A_target_addressed_in_the_other_family_is_matched_by_a_network_of_that_family()
    {
        Assert.SkipWhen(!Socket.OSSupportsIPv6, "this host has no IPv6");
        ISnmpListener six;
        try { six = Serve("by-six", IPAddress.IPv6Loopback); }
        catch (SocketException) { Assert.Skip("this host has no IPv6 loopback"); return; }

        await using (six)
        {
            HostApplicationBuilder builder = Builder(new Dictionary<string, string?>
            {
                ["Fathom:Environments:lab:Targets:0:Name"] = "six-1",
                ["Fathom:Environments:lab:Targets:0:Address"] = $"[::1]:{six.EndPoint.Port}",
                ["Fathom:Environments:lab:Policies:0"] = "p0",                         // in force where it is assigned
                ["Fathom:Policies:p0:When"] = "In(\"::1/128\")",
                ["Fathom:Policies:p0:Set:Retries"] = "4",
                // An IPv4 network must not claim it, which is the half a family-blind match would get wrong.
                ["Fathom:Environments:lab:Policies:1"] = "p1",                         // in force where it is assigned
                ["Fathom:Policies:p1:When"] = "In(\"127.0.0.0/8\")",
                ["Fathom:Policies:p1:Set:Retries"] = "9",
            });
            using IHost host = builder.Build();
            await host.StartAsync();

            FathomEnvironments environment = host.Services.GetRequiredService<FathomEnvironments>();
            Assert.Equal(4, environment.Targets["six-1"].Target.Retries);
            SnmpVariableSet read = await host.Services.GetRequiredService<ISnmpChannelFactory>()
                .Create(environment.Targets["six-1"].Target).ReadAsync(["sysName.0"]);
            Assert.Equal("by-six", read.Get<string>("sysName.0"));
            await host.StopAsync();
        }
    }

    // ── addressed by name ──────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// <b>The order is resolve, then select.</b> A name has no address until something resolves it, and the
    /// composition resolves before the policies run — so a network matches a target addressed by name, on the
    /// address the name turned out to have. This is the crossing the two features have with each other.
    /// </summary>
    [Fact]
    public async Task A_target_addressed_by_name_is_matched_by_the_network_its_name_resolved_to()
    {
        await using ISnmpListener device = Serve("by-name");
        HostApplicationBuilder builder = Builder(new Dictionary<string, string?>
        {
            ["Fathom:Environments:lab:Targets:0:Name"] = "named-1",
            ["Fathom:Environments:lab:Targets:0:Address"] = $"localhost:{device.EndPoint.Port}",
            ["Fathom:Environments:lab:Targets:0:Community"] = "wrong",
            ["Fathom:Environments:lab:Policies:0"] = "p0",                         // in force where it is assigned
            ["Fathom:Policies:p0:When"] = "In(\"127.0.0.0/8\")",                            // localhost resolves into this
            ["Fathom:Policies:p0:Set:Community"] = "public",
        });
        using IHost host = builder.Build();
        await host.StartAsync();

        FathomEnvironments environment = host.Services.GetRequiredService<FathomEnvironments>();
        SnmpTarget target = environment.Targets["named-1"].Target;
        Assert.IsType<DnsEndPoint>(target.EndPoint);                                       // still a name
        Assert.NotNull(target.Resolved);                                                   // with an address behind it
        Assert.Equal("public", target.Community.Reveal());                                 // and the network matched on that address

        SnmpVariableSet read = await host.Services.GetRequiredService<ISnmpChannelFactory>().Create(target).ReadAsync(["sysName.0"]);
        Assert.Equal("by-name", read.Get<string>("sysName.0"));
        await host.StopAsync();
    }

    /// <summary>A predicate reaches the resolved address too, which is the escape hatch when a network is the wrong shape of question.</summary>
    [Fact]
    public async Task A_predicate_selects_a_named_target_by_the_port_its_name_resolved_to()
    {
        await using ISnmpListener device = Serve("by-predicate");
        HostApplicationBuilder builder = Builder(new Dictionary<string, string?>
        {
            ["Fathom:Environments:lab:Targets:0:Name"] = "named-1",
            ["Fathom:Environments:lab:Targets:0:Address"] = $"localhost:{device.EndPoint.Port}",
            ["Fathom:Environments:lab:Policies:0"] = "p0",                         // in force where it is assigned
            ["Fathom:Policies:p0:When"] = $"ResolvedEndPoint.Port == {device.EndPoint.Port}",
            ["Fathom:Policies:p0:Set:Retries"] = "5",
        });
        using IHost host = builder.Build();
        await host.StartAsync();

        Assert.Equal(5, host.Services.GetRequiredService<FathomEnvironments>().Targets["named-1"].Target.Retries);
        await host.StopAsync();
    }

    /// <summary>
    /// A predicate that needs an address cannot judge a target that has none yet, so it does not select it —
    /// and above all does not bring the composition down. Found by <c>TargetingTests</c>: the tree composes
    /// from what is known at the time, and listing a configuration's targets resolves nothing at all.
    /// </summary>
    [Fact]
    public void A_predicate_that_needs_an_address_does_not_select_a_target_that_is_still_a_name()
    {
        FathomConfiguration configuration = new FathomConfiguration()
            .Environment("lab", lab => lab
                .Assign("port")
                .Target("by-name", "switch.example.invalid")
                .Target("by-number", "10.0.0.1:161"))
            .Policy("port", p => p.Where("ResolvedEndPoint.Port == 161").Modify(set => set.Retries = 6));

        SnmpTarget[] targets = [.. FathomConfiguration.Targets(configuration)];                   // resolves nothing

        Assert.Equal(2, targets[0].Retries);                                               // the name: not judged, not selected
        Assert.Equal(6, targets[1].Retries);                                               // the number: judged, and selected
    }

    // ── addressed by neither: swept, or resolved from a service ────────────────────────────────────

    /// <summary>
    /// A network is swept into targets — its hosts, so a <c>/30</c> is two addresses and not four, the
    /// network and broadcast addresses being no one's — and a policy over a narrower network picks one out.
    /// </summary>
    [Fact]
    public async Task A_swept_network_becomes_targets_and_a_narrower_policy_selects_among_them()
    {
        HostApplicationBuilder builder = Builder(new Dictionary<string, string?>
        {
            ["Fathom:Environments:lab:Timeout"] = "00:00:00.2",
            ["Fathom:Environments:lab:Retries"] = "0",
            ["Fathom:Environments:lab:Scopes:net:Discover:Service"] = "127.0.0.16/30",                      // hosts .17 and .18
            ["Fathom:Environments:lab:Policies:0"] = "p0",                         // in force where it is assigned
            ["Fathom:Policies:p0:When"] = "In(\"127.0.0.16/31\")",                          // .16 and .17, so one of them
            ["Fathom:Policies:p0:Set:Community"] = "nearer",
        });
        using IHost host = builder.Build();
        await host.StartAsync();

        FathomEnvironments environment = host.Services.GetRequiredService<FathomEnvironments>();
        Assert.Equal(["127.0.0.17", "127.0.0.18"], environment.Targets.Select(t => t.Name).Order(StringComparer.Ordinal));
        Assert.Equal("nearer", environment.Targets["127.0.0.17"].Target.Community.Reveal());       // inside the /31
        Assert.Equal("public", environment.Targets["127.0.0.18"].Target.Community.Reveal());       // outside it
        await host.StopAsync();
    }

    /// <summary>A service resolves to endpoints, and the targets it produced are selected like any others.</summary>
    [Fact]
    public async Task A_service_resolves_to_targets_that_a_policy_then_selects()
    {
        await using ISnmpListener device = Serve("by-service");
        HostApplicationBuilder builder = Builder(new Dictionary<string, string?>
        {
            ["Fathom:Environments:lab:Scopes:dc-a:Discover:Service"] = "snmp://switches",
            ["Services:switches:snmp:0"] = $"127.0.0.1:{device.EndPoint.Port}",
            ["Fathom:Environments:lab:Policies:0"] = "p0",                         // in force where it is assigned
            ["Fathom:Policies:p0:When"] = "In(\"127.0.0.0/8\")",
            ["Fathom:Policies:p0:Set:Community"] = "public",
            ["Fathom:Policies:p0:Set:Retries"] = "3",
        });
        using IHost host = builder.Build();
        await host.StartAsync();

        FathomEnvironments environment = host.Services.GetRequiredService<FathomEnvironments>();
        SnmpTarget resolved = Assert.Single(environment.Targets.Select(node => node.Target));
        Assert.Equal(3, resolved.Retries);
        SnmpVariableSet read = await host.Services.GetRequiredService<ISnmpChannelFactory>().Create(resolved).ReadAsync(["sysName.0"]);
        Assert.Equal("by-service", read.Get<string>("sysName.0"));
        await host.StopAsync();
    }

    // ── the two ways of selecting, in one configuration ─────────────────────────────────────────────────

    /// <summary>
    /// Where a target sits and what a target is, settling the same word in one configuration. The tree speaks
    /// first, outermost to nearest, and the policies speak last — so a scope's word is what a target keeps
    /// only where no policy selects it.
    /// </summary>
    [Fact]
    public async Task A_scope_and_a_policy_settle_the_same_word_and_the_policy_speaks_last()
    {
        HostApplicationBuilder builder = Builder(new Dictionary<string, string?>
        {
            ["Fathom:Environments:lab:Retries"] = "1",                                                      // the environment
            ["Fathom:Environments:lab:Scopes:dc-a:Retries"] = "2",                                          // the scope, nearer
            ["Fathom:Environments:lab:Scopes:dc-a:Targets:0:Name"] = "core-1",
            ["Fathom:Environments:lab:Scopes:dc-a:Targets:0:Address"] = "10.0.0.1",
            ["Fathom:Environments:lab:Scopes:dc-a:Targets:1:Name"] = "core-2",
            ["Fathom:Environments:lab:Scopes:dc-a:Targets:1:Address"] = "10.0.0.2",
            ["Fathom:Environments:lab:Scopes:dc-a:Targets:1:Channel:Retries"] = "3",                        // its own row, nearer still
            ["Fathom:Environments:lab:Scopes:dc-b:Targets:0:Name"] = "edge-1",
            ["Fathom:Environments:lab:Scopes:dc-b:Targets:0:Address"] = "10.1.0.9",
            ["Fathom:Environments:lab:Policies:0"] = "p0",                         // in force where it is assigned
            ["Fathom:Policies:p0:When"] = "Name.StartsWith(\"core-\")",                              // and the second axis, last
            ["Fathom:Policies:p0:Set:Retries"] = "7",
        });
        using IHost host = builder.Build();
        FathomEnvironments environment = host.Services.GetRequiredService<FathomEnvironments>();

        Assert.Equal(7, environment.Targets["core-1"].Target.Retries);                             // the scope said 2; the policy selects it
        Assert.Equal(7, environment.Targets["core-2"].Target.Retries);                             // its own row said 3; the policy still speaks last
        Assert.Equal(1, environment.Targets["edge-1"].Target.Retries);                             // selected by nothing: the environment's word
    }

    /// <summary>Selecting a set to operate on is not selecting a set to state facts about: a view carries nothing.</summary>
    [Fact]
    public async Task A_view_narrows_what_an_operation_touches_and_states_nothing()
    {
        await using ISnmpListener device = Serve("viewed");
        HostApplicationBuilder builder = Builder(new Dictionary<string, string?>
        {
            ["Fathom:Environments:lab:Scopes:dc-a:Targets:0:Name"] = "core-1",
            ["Fathom:Environments:lab:Scopes:dc-a:Targets:0:Address"] = $"127.0.0.1:{device.EndPoint.Port}",
            ["Fathom:Environments:lab:Scopes:dc-a:Targets:1:Name"] = "edge-1",
            ["Fathom:Environments:lab:Scopes:dc-a:Targets:1:Address"] = $"127.0.0.1:{device.EndPoint.Port}",
            ["Fathom:Environments:lab:Scopes:dc-a:Targets:1:Community"] = "public-too",      // the same box under a second credential is a second conversation
        });
        using IHost host = builder.Build();
        FathomEnvironments environment = host.Services.GetRequiredService<FathomEnvironments>();

        IFathomScope cores = environment.Where(target => target.Name.StartsWith("core", StringComparison.Ordinal));

        Assert.Equal(["core-1"], cores.Targets.Select(target => target.Name));
        Assert.Same(environment.Targets["core-1"], cores["core-1"]);                               // the very same node, never a copy
        Assert.Equal(2, environment.Targets.Count);                                        // and the environment is untouched
        List<SnmpVariableSample> read = await cores.GetAsync(["sysName.0"]).ToListAsync();
        Assert.Equal(["core-1"], read.Select(sample => sample.Target));                    // the view is the blast radius
    }
}
