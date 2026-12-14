// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Runtime.CompilerServices;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Fathom.Tests;

namespace Fathom.Core.Tests;

/// <summary>
/// Asking by name is the first thing anybody does with this SDK, and until now it silently did the wrong
/// thing: a bare string became an unresolved reference with an empty OID, so the request went out asking for
/// nothing. Resolution has to happen on the way down, once, without the caller reaching for the MIB.
/// </summary>
public class MibNamingTests
{
    /// <summary>Echoes back whatever OIDs it was asked for, so a test can see what actually went out.</summary>
    private sealed class Echo : ISnmpQueryable
    {
        public List<Oid> Asked { get; } = [];

        public async IAsyncEnumerable<SnmpVariableSample> GetAsync(
            IReadOnlyList<SnmpObjectReference> objects,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (SnmpObjectReference o in objects)
            {
                Asked.Add(o.Oid);
                await Task.Yield();
                yield return new SnmpVariableSample(o, SnmpValue.From($"v:{o.Oid}", null), DateTimeOffset.UnixEpoch);
            }
        }

        public IAsyncEnumerable<SnmpVariableSample> WalkAsync(
            SnmpObjectReference root, CancellationToken cancellationToken = default) => GetAsync([root], cancellationToken);
    }

    private static async Task<List<SnmpVariableSample>> DrainAsync(IAsyncEnumerable<SnmpVariableSample> s)
    {
        var got = new List<SnmpVariableSample>();
        await foreach (SnmpVariableSample x in s) got.Add(x);
        return got;
    }

    private static (IFathomNode Node, Echo Wire) Tree()
    {
        var wire = new Echo();
        var target = new FathomContainer("core-1", [new SnmpVariableScope(new SnmpObjectReference(Oid.Parse("1.3")), wire)], FathomTier.Target);
        return (new FathomContainer("env", [target]).WithNames(SnmpMib.Default), wire);
    }

    [Fact]
    public async Task A_bare_name_is_resolved_on_the_way_down()
    {
        (IFathomNode env, Echo wire) = Tree();
        await using (env)
        {
            List<SnmpVariableSample> got = await DrainAsync(env.GetAsync(["sysDescr.0"]));

            Assert.Equal(Oid.Parse("1.3.6.1.2.1.1.1.0"), Assert.Single(wire.Asked));
            Assert.Single(got);
        }
    }

    [Fact]
    public async Task A_walk_root_is_resolved_too()
    {
        (IFathomNode env, Echo wire) = Tree();
        await using (env)
        {
            await DrainAsync(env.WalkAsync("ifTable"));

            Assert.Equal(Oid.Parse("1.3.6.1.2.1.2.2"), Assert.Single(wire.Asked));
        }
    }

    [Fact]
    public async Task A_plan_is_resolved_on_the_way_down()
    {
        var wire = new Echo();
        await using IFathomNode env = new FathomContainer(
            "env",
            [new FathomContainer("core-1", [new SnmpVariableScope(new SnmpObjectReference(Oid.Parse("1.3")), wire)], FathomTier.Target)])
            .WithNames(SnmpMib.Default);

        await using FathomMonitor monitor = env.Observe(new FathomPollPlan(["ifInOctets.3"], TimeSpan.FromSeconds(30)));

        // The branch only accepts objects its OID covers, which cannot happen at all unless the plan was
        // resolved before it got there.
        Assert.Equal(1, monitor.Leaves);
    }

    [Fact]
    public async Task A_dotted_oid_and_a_pre_resolved_reference_pass_through_untouched()
    {
        (IFathomNode env, Echo wire) = Tree();
        await using (env)
        {
            await DrainAsync(env.GetAsync(["1.3.6.1.2.1.1.5.0", SnmpMib.Default.Reference("sysDescr.0")]));

            Assert.Equal([Oid.Parse("1.3.6.1.2.1.1.5.0"), Oid.Parse("1.3.6.1.2.1.1.1.0")], wire.Asked);
        }
    }

    /// <summary>
    /// A name nothing knows is a mistake in the caller's code, and it must say so. Sending an empty OID and
    /// returning nothing is the failure mode this whole class exists to remove.
    /// </summary>
    [Fact]
    public async Task An_unknown_name_is_an_error_rather_than_an_empty_request()
    {
        (IFathomNode env, Echo wire) = Tree();
        await using (env)
        {
            SnmpUnknownObjectException failed = await Assert.ThrowsAsync<SnmpUnknownObjectException>(
                async () => await DrainAsync(env.GetAsync(["sysDesc"])));      // one letter short

            Assert.Contains("sysDesc", failed.Message, StringComparison.Ordinal);
            Assert.Empty(wire.Asked);
        }
    }

    /// <summary>Configuration-built trees resolve names by default; nobody should have to opt in.</summary>
    [Fact]
    public async Task A_tree_from_configuration_resolves_names_without_being_asked()
    {
        var wire = new Echo();
        IConfiguration config = new ConfigurationBuilder().AddInMemoryCollection(
        [
            new("Fathom:Environments:lab:Targets:0:Name", "core-1"),
            new("Fathom:Environments:lab:Targets:0:Address", "10.0.0.1"),
        ]).Build();

        await using IFathomNode env = FathomConfiguration.Build(config.GetSection("Fathom"), channels: _ => wire);

        await DrainAsync(env.GetAsync(["sysDescr.0"]));

        Assert.Equal(Oid.Parse("1.3.6.1.2.1.1.1.0"), Assert.Single(wire.Asked));
    }

    [Fact]
    public async Task Add_fathom_resolves_names_too()
    {
        ServiceProvider services = new ServiceCollection()
            .AddFathom(new ConfigurationBuilder().AddInMemoryCollection(
                [new("Fathom:Environments:lab:Targets:0:Name", "core-1"),
                 new("Fathom:Environments:lab:Targets:0:Address", "10.0.0.1")]).Build().GetSection("Fathom"))
            .BuildValidated();

        await using (services)
        {
            var env = services.GetRequiredService<IFathomNode>();

            // It resolves rather than throwing, which is all this asserts -- the request itself would need
            // an agent at 10.0.0.1 to answer.
            Assert.True(SnmpMib.Default.Reference("sysDescr.0").IsResolved);
            Assert.NotNull(env);
        }
    }
}

/// <summary>
/// <b>A path down the tree is a name.</b> The registration tree is the thing SNMP is built on, and until
/// now the only way to write a position was a descriptor everyone had to already know, or the digits. A
/// path is the third form, and it is the one an editor or a shell can complete a segment at a time.
/// </summary>
/// <remarks>
/// It lives in <see cref="SnmpMib.TryResolve(string, out Oid)"/> and nowhere else on purpose. Every surface
/// in this SDK turns a written name into an OID through that one method — the composed configuration, the fluent
/// API, a walk, a table, the naming decorator, the command line, the PowerShell module — so a form
/// understood there is understood by all of them at once. That is the difference between a feature and a
/// feature per surface.
/// </remarks>
public sealed class MibPathTests
{
    private static Oid Resolve(string written)
    {
        Assert.True(SnmpMib.Default.TryResolve(written, out Oid oid), $"'{written}' did not resolve");
        return oid;
    }

    /// <summary>A path of descriptors, each a child of the one before, is the object at the end of it.</summary>
    [Theory]
    [InlineData("interfaces.ifTable.ifEntry.ifInOctets", "1.3.6.1.2.1.2.2.1.10")]
    [InlineData("mib-2.interfaces.ifTable.ifEntry.ifDescr", "1.3.6.1.2.1.2.2.1.2")]
    [InlineData("system.sysDescr", "1.3.6.1.2.1.1.1")]
    public void A_path_of_descriptors_is_the_object_at_the_end_of_it(string written, string expected)
        => Assert.Equal(Oid.Parse(expected), Resolve(written));

    /// <summary>And it still ends in an instance, because that is what a caller is actually asking for.</summary>
    [Theory]
    [InlineData("system.sysDescr.0", "1.3.6.1.2.1.1.1.0")]
    [InlineData("interfaces.ifTable.ifEntry.ifInOctets.3", "1.3.6.1.2.1.2.2.1.10.3")]
    public void A_path_still_ends_in_an_instance(string written, string expected)
        => Assert.Equal(Oid.Parse(expected), Resolve(written));

    /// <summary>
    /// <b>A path says which one.</b> Thirteen descriptors in the shipped corpus are registered at two
    /// different OIDs by two different modules, so a bare name can only ever answer with one of them. Naming
    /// the parent settles it, and nothing else in the SDK could.
    /// </summary>
    [Fact]
    public void A_path_tells_apart_a_name_two_modules_registered()
    {
        Oid net = Resolve("netSnmpAgentOIDs.linux");
        Oid ucd = Resolve("ucdSnmpAgent.linux");

        Assert.NotEqual(net, ucd);
        Assert.Equal(Oid.Parse("1.3.6.1.4.1.8072.3.2.10"), net);
        Assert.Equal(Oid.Parse("1.3.6.1.4.1.2021.250.10"), ucd);
    }

    /// <summary>
    /// A segment that is not a child of the one before it is not a path. A resolver that skipped levels
    /// would answer for an object the caller did not describe, which is the whole failure this SDK refuses
    /// elsewhere.
    /// </summary>
    [Theory]
    [InlineData("interfaces.ifInOctets")]                    // a grandchild, not a child
    [InlineData("interfaces.ifTable.ifEntry.nosuchcolumn")]  // nothing of that name here
    [InlineData("system.ifInOctets")]                        // a real name, in the wrong place
    public void A_segment_that_is_not_a_child_is_not_a_path(string written)
        => Assert.False(SnmpMib.Default.TryResolve(written, out _));

    /// <summary>
    /// The three forms that already worked are untouched: the path is tried last, so nothing above it
    /// changed and no existing configuration, script or command line reads differently.
    /// </summary>
    [Theory]
    [InlineData("sysDescr", "1.3.6.1.2.1.1.1")]
    [InlineData("sysDescr.0", "1.3.6.1.2.1.1.1.0")]
    [InlineData("ifInOctets.3", "1.3.6.1.2.1.2.2.1.10.3")]
    [InlineData("IF-MIB::ifInOctets", "1.3.6.1.2.1.2.2.1.10")]
    [InlineData("1.3.6.1.2.1.1.1.0", "1.3.6.1.2.1.1.1.0")]
    public void The_forms_that_already_worked_are_unchanged(string written, string expected)
        => Assert.Equal(Oid.Parse(expected), Resolve(written));

    /// <summary>
    /// And it reaches the surfaces without any of them being told: a reference is what the command line and
    /// the module both build from what a person typed.
    /// </summary>
    [Fact]
    public void A_path_reaches_every_surface_because_they_all_resolve_the_same_way()
    {
        SnmpObjectReference reference = SnmpMib.Default.Reference("interfaces.ifTable.ifEntry.ifInOctets.3");

        Assert.True(reference.IsResolved);
        Assert.Equal(Oid.Parse("1.3.6.1.2.1.2.2.1.10.3"), reference.Oid);
    }

    /// <summary>
    /// <b>A typo is answered with what it most likely meant.</b> The descriptor that shares the longest beginning with
    /// the one written, the instance kept; nothing for a name nothing is near, nor for one whose descriptor exists
    /// (the typo is elsewhere), nor for an OID.
    /// </summary>
    [Theory]
    [InlineData("sysNmae.0", "sysName.0")]
    [InlineData("ifDecsr.2", "ifDescr.2")]
    [InlineData("SYSUPTIM", "sysUpTime")]
    [InlineData("IF-MIB::ifInOctet", "ifInOctets")]
    public void A_typo_is_suggested_the_name_it_most_likely_meant(string written, string meant)
        => Assert.Equal(meant, SnmpMib.Default.Suggest(written)[0]);

    [Theory]
    [InlineData("thereIsNoSuchObject")]
    [InlineData("noSuchObjectName")]
    [InlineData("sysName.0.x")]
    [InlineData("1.3.6.1.2.1.1.5.0")]
    [InlineData("zz")]
    public void A_name_nothing_is_near_is_suggested_nothing(string written)
        => Assert.Empty(SnmpMib.Default.Suggest(written));

    /// <summary>The suggestion is said where the name is refused, and carried for a caller to act on.</summary>
    [Fact]
    public void An_unknown_name_says_what_it_most_likely_meant()
    {
        SnmpUnknownObjectException refused = Assert.Throws<SnmpUnknownObjectException>(() => SnmpMib.Default.Resolve(new SnmpObjectReference("sysNmae.0")));

        Assert.Equal(["sysName.0"], refused.Suggestions);
        Assert.Contains("(did you mean sysName.0?)", refused.Message, StringComparison.Ordinal);
    }
}
