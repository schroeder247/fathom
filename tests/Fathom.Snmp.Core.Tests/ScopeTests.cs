// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>The Collection Audit, applied to the composite.</b> A scope conceptually <i>is</i> a set of targets,
/// so it implements the collection interface for that shape, indexes by its natural key, and every
/// narrowing returns the same type — a subset of a scope is a scope, with every verb still on it.
/// </summary>
/// <remarks>
/// PHILOSOPHY.md records that this exact audit already caught this exact miss once: "env was not enumerable
/// and had no env[\"name\"] — the one tier that failed was the one the user's criterion named". The rebuilt
/// composite had reintroduced it, with `Children` and nothing else.
/// </remarks>
public class ScopeTests
{
    /// <summary>
    /// <b>A name means one scope, and the collection is what says so.</b> Its documentation promised that, but it was an
    /// array searched for the first match, so a second scope of a name was accepted and then never found. Now the second
    /// is refused where it is added, and a name is looked up, not scanned for.
    /// </summary>
    [Fact]
    public async Task A_second_scope_of_a_name_is_refused_where_it_is_added()
    {
        await using FathomScope first = FathomScope.Of("dc-a", []);
        await using FathomScope second = FathomScope.Of("DC-A", []);
        await using FathomScope other = FathomScope.Of("dc-b", []);

        ArgumentException refused = Assert.Throws<ArgumentException>(() => new FathomScopeCollection([first, second]));
        Assert.Contains("DC-A", refused.Message, StringComparison.Ordinal);

        FathomScopeCollection scopes = [first, other];
        Assert.Same(other, scopes["DC-B"]);
        Assert.False(scopes.TryGet("dc-c", out _));
    }

    private sealed class Wire(string name) : ISnmpQueryable
    {
        public async IAsyncEnumerable<SnmpVariableSample> GetAsync(
            IReadOnlyList<SnmpObjectReference> objects,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            foreach (SnmpObjectReference o in objects)
            {
                await Task.Yield();
                yield return new SnmpVariableSample(o, SnmpValue.From($"v:{name}", null), DateTimeOffset.UnixEpoch);
            }
        }

        public IAsyncEnumerable<SnmpVariableSample> WalkAsync(SnmpObjectReference root, CancellationToken ct = default)
            => GetAsync([root], ct);
    }

    private static SnmpTarget Target(string name, string address) => new()
    {
        Name = name,
        EndPoint = SnmpAddress.Parse(address),
    };

    /// <summary>Two racks: dc-a holds core-1 and core-2, dc-b holds edge-1.</summary>
    /// <summary>
    /// A decorator of a tier implements that tier: wrapping the environment keeps its scopes, its indexers
    /// and Where, and the decoration follows navigation, so a target reached through a named environment
    /// can still be asked by name. Structure passes through; behaviour is what is wrapped.
    /// </summary>
    [Fact]
    public async Task A_decorated_environment_keeps_its_tier_and_the_decoration_follows_navigation()
    {
        await using FathomEnvironment env = Environment();

        IFathomEnvironment named = env.WithNames(SnmpMib.Default);

        Assert.Equal(env.Scopes.Count, named.Scopes.Count);
        Assert.Equal(env.Targets, named.Targets);
        IFathomTargetNode core1 = named.Scopes["dc-a"]["core-1"];
        Assert.Equal("core-1", core1.Target.Name);
        Assert.Equal(["core-1", "core-2"], named.Where(t => t.Name.StartsWith("core", StringComparison.Ordinal)).Targets.Select(t => t.Name));

        // The environment was built without a MIB, so a name reaches the wire unresolved -- unless the
        // decoration is still there at the target reached through the decorated environment.
        SnmpVariableSample sample = await core1.GetAsync(["sysName.0"]).FirstAsync();
        Assert.True(sample.Object.IsResolved, "the name should have been resolved by the decoration");
        Assert.Equal("1.3.6.1.2.1.1.5.0", sample.Object.Oid.ToString());

        // And one tier further: the branch reached through the decorated target is decorated too.
        ISnmpVariableScope leaf = core1.Variables["sysName.0"];
        SnmpVariableSample fromLeaf = await leaf.GetAsync(["sysName.0"]).FirstAsync();
        Assert.True(fromLeaf.Object.IsResolved, "the decoration should reach the leaf");
    }

    private static FathomEnvironment Environment() => new(
    [
        FathomScope.Of("dc-a",
        [
            new FathomTargetNode(Target("core-1", "10.0.0.1"), new Wire("core-1")),
            new FathomTargetNode(Target("core-2", "10.0.0.2"), new Wire("core-2")),
        ]),
        FathomScope.Of("dc-b",
        [
            new FathomTargetNode(Target("edge-1", "10.9.0.1"), new Wire("edge-1")),
        ]),
    ]);

    // ── it is the collection it conceptually is ────────────────────────────────────────────────────

    [Fact]
    public async Task A_scope_enumerates_the_targets_beneath_it()
    {
        await using FathomScope env = Environment();

        Assert.Equal(["core-1", "core-2", "edge-1"], env.Targets.Select(t => t.Name));
        Assert.Equal(3, env.Count);
        Assert.Equal(["core-1", "core-2", "edge-1"], env.Select(t => t.Name));   // IEnumerable<FathomTargetNode>
    }

    /// <summary>The natural key of a target is its name, so the indexer takes one.</summary>
    [Fact]
    public async Task A_target_is_reachable_by_name()
    {
        await using FathomScope env = Environment();

        Assert.Equal("core-1", env["core-1"].Target.Name);
        Assert.True(env.TryGet("edge-1", out IFathomTargetNode? edge));
        Assert.Equal("edge-1", edge!.Target.Name);
        Assert.False(env.TryGet("nope", out _));
    }

    [Fact]
    public async Task An_unknown_name_throws_from_the_indexer()
    {
        await using FathomScope env = Environment();

        KeyNotFoundException failed = Assert.Throws<KeyNotFoundException>(() => env["nope"]);
        Assert.Contains("nope", failed.Message, StringComparison.Ordinal);
    }

    /// <summary>A named scope is reachable as one, and is itself a scope.</summary>
    [Fact]
    public async Task A_named_scope_is_reachable_and_is_a_scope()
    {
        await using FathomScope env = Environment();

        IFathomScope dcA = env.Scopes["dc-a"];

        Assert.Equal(["core-1", "core-2"], dcA.Targets.Select(t => t.Name));
        Assert.Equal(["dc-a", "dc-b"], env.Scopes.Select(s => s.Name));
    }

    // ── narrowing preserves the type and the verbs ─────────────────────────────────────────────────

    /// <summary>
    /// The heart of the audit: <c>Where</c> narrows a <i>set</i>, so it returns the same type the way
    /// <c>IQueryable.Where</c> returns <c>IQueryable</c>. If it returned a list, every verb would have to be
    /// written again for the narrowed thing.
    /// </summary>
    [Fact]
    public async Task Where_returns_a_scope_with_every_verb_still_on_it()
    {
        await using FathomScope env = Environment();

        IFathomScope core = env.Where(t => t.Name.StartsWith("core", StringComparison.Ordinal));

        Assert.Equal(["core-1", "core-2"], core.Targets.Select(t => t.Name));
        Assert.Equal("core-1", core["core-1"].Target.Name);                      // the indexer survives
        Assert.Single(core.Where(t => t.Name.EndsWith('2')));                    // and narrows again
    }

    [Fact]
    public async Task A_narrowed_scope_reads_only_what_it_narrowed_to()
    {
        await using FathomScope env = Environment();

        List<SnmpVariableSample> got = await env
            .Where(t => t.Name == "edge-1")
            .GetAsync(["1.3.6.1.2.1.1.1.0"])
            .ToListAsync();

        Assert.Equal("edge-1", Assert.Single(got).Target);
    }

    /// <summary>Narrowing by predicate over the target's own facts, which is what an operator groups by.</summary>
    [Fact]
    public async Task A_scope_may_be_narrowed_by_any_fact_about_the_target()
    {
        await using FathomScope env = Environment();

        IFathomScope tenNine = env.Where(t => t.ResolvedEndPoint.Address.ToString().StartsWith("10.9", StringComparison.Ordinal));

        Assert.Equal(["edge-1"], tenNine.Targets.Select(t => t.Name));
    }

    // ── the tree still works ───────────────────────────────────────────────────────────────────────

    /// <summary>Reading the whole environment still merges every target beneath it, stamped.</summary>
    [Fact]
    public async Task Reading_a_scope_merges_everything_beneath_it()
    {
        await using FathomScope env = Environment();

        List<SnmpVariableSample> got = await env.GetAsync(["1.3.6.1.2.1.1.1.0"]).ToListAsync();

        Assert.Equal(["core-1", "core-2", "edge-1"], got.Select(s => s.Target).Order());
        Assert.Equal(["dc-a", "dc-a", "dc-b"], got.Select(s => s.Scope).Order());
    }

    /// <summary>A scope is an IFathomNode, so everything written against the composite still applies to it.</summary>
    [Fact]
    public async Task A_scope_is_still_a_node()
    {
        await using FathomScope env = Environment();

        Assert.IsAssignableFrom<IFathomNode>(env);
        Assert.IsAssignableFrom<ISnmpQueryable>(env);
        Assert.IsAssignableFrom<IFathomPollable>(env);
    }
}

/// <summary>
/// The collection surface has to reach the environment a <i>deployment</i> gets, not only one built by hand
/// in a test — that is the rung PHILOSOPHY.md records failing this audit before.
/// </summary>
public class ConfiguredScopeTests
{
    private static FathomScope Tree() => FathomConfiguration.Build(
        new ConfigurationBuilder()
            .AddJsonStream(new MemoryStream(System.Text.Encoding.UTF8.GetBytes("""
            {
              "Fathom": {
                "Environments": {
                  "lab": {
                    "Scopes": {
                      "dc-a": {
                        "Targets": [
                          {
                            "Address": "10.0.0.1",
                            "Name": "core-1"
                          },
                          {
                            "Address": "10.0.0.2",
                            "Name": "core-2"
                          }
                        ]
                      },
                      "dc-b": {
                        "Targets": [
                          {
                            "Address": "10.9.0.1",
                            "Name": "edge-1"
                          }
                        ]
                      }
                    }
                  }
                }
              }
            }
            """)))
            .Build()
            .GetSection("Fathom"),
        channels: _ => AsyncEnumerable.Empty<SnmpVariableSample>().AsQueryable())["lab"];

    [Fact]
    public async Task A_configured_environment_is_a_scope()
    {
        await using FathomScope env = Tree();

        Assert.Equal(["core-1", "core-2", "edge-1"], env.Targets.Select(t => t.Name));
        Assert.Equal("10.0.0.1", env["core-1"].Target.ResolvedEndPoint.Address.ToString());
        Assert.Equal(["dc-a", "dc-b"], env.Scopes.Select(s => s.Name));
        Assert.Equal(["core-1", "core-2"], env.Scopes["dc-a"].Targets.Select(t => t.Name));
        Assert.Equal(["core-1", "core-2"], env.Where(t => t.Name.StartsWith("core", StringComparison.Ordinal)).Targets.Select(t => t.Name));
    }
}

/// <summary>A source that answers nothing, for tests about shape rather than values.</summary>
internal static class EmptyQueryable
{
    public static ISnmpQueryable AsQueryable(this IAsyncEnumerable<SnmpVariableSample> _) => new Nothing();

    private sealed class Nothing : ISnmpQueryable
    {
        public IAsyncEnumerable<SnmpVariableSample> GetAsync(IReadOnlyList<SnmpObjectReference> o, CancellationToken ct = default)
            => AsyncEnumerable.Empty<SnmpVariableSample>();

        public IAsyncEnumerable<SnmpVariableSample> WalkAsync(SnmpObjectReference root, CancellationToken ct = default)
            => AsyncEnumerable.Empty<SnmpVariableSample>();
    }
}
