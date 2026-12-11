// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Xunit;

namespace Fathom.Testing.Containers.Tests;

/// <summary>
/// snmpsim is the control: the same variables a Fathom agent serves in process, answered by an independent
/// implementation. Where the two agree object for object, a test of a caller's code that passes against both has
/// tested the caller, not Fathom's agent.
/// </summary>
public sealed class SnmpSimContainerTests
{
    private static string Recording => Path.Combine(AppContext.BaseDirectory, "Fixtures", "core-2.snmprec");

    private static async Task<List<string>> WalkAsync(FathomContext context, SnmpTarget target, string root)
    {
        ISnmpChannel channel = context.Channels.Create(target with { Timeout = TimeSpan.FromSeconds(2), Retries = 1 });
        return await channel.WalkAsync(root, TestContext.Current.CancellationToken)
            .Select(sample => $"{sample.Object} = {sample.Value.Type} {sample.Value}")
            .ToListAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task It_needs_values() => await Assert.ThrowsAsync<ArgumentNullException>(() => SnmpSimContainer.StartAsync(null!, TestContext.Current.CancellationToken));

    [Fact]
    public async Task It_needs_a_community() => await Assert.ThrowsAsync<ArgumentException>(
        () => SnmpSimContainer.StartAsync(SnmpVariableSet.Empty(), string.Empty, TestContext.Current.CancellationToken));

    /// <summary>snmpsim takes a recording's community from its file name, so a community that names a folder is refused before anything starts.</summary>
    [Fact]
    public async Task A_community_that_cannot_be_a_file_name_is_refused() => await Assert.ThrowsAsync<ArgumentException>(
        () => SnmpSimContainer.StartAsync(SnmpVariableSet.Empty(), "../public", TestContext.Current.CancellationToken));

    /// <summary>The control fact: the lab's core-2, every object, read the same from Fathom's agent and from snmpsim's.</summary>
    [ContainerFact]
    public async Task The_control_answers_a_recording_as_a_fathom_agent_does()
    {
        SnmpVariableSet recorded = SnmpRecording.LoadSnmprec(Recording, SnmpMib.Default);
        await using ISnmpListener fathom = recorded.Serve(community: "public");
        await using SnmpSimContainer control = await SnmpSimContainer.StartAsync(recorded, TestContext.Current.CancellationToken);
        await using FathomContext context = FathomContext.From(new FathomConfiguration());

        List<string> fromFathom = await WalkAsync(context, fathom.Target, "1.3.6.1");
        List<string> fromControl = await WalkAsync(context, control.Target, "1.3.6.1");

        Assert.Equal(62, fromFathom.Count);
        Assert.Equal(fromFathom, fromControl);
    }

    [ContainerFact]
    public async Task It_answers_one_object_as_the_set_holds_it()
    {
        SnmpVariableSet values = SnmpVariableSet.From([new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("control-1"))], SnmpMib.Default);
        await using SnmpSimContainer control = await SnmpSimContainer.StartAsync(values, TestContext.Current.CancellationToken);
        await using FathomContext context = FathomContext.From(new FathomConfiguration());

        SnmpVariableSet read = await context.Channels.Create(control.Target).ReadAsync(["sysName"], cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal("control-1", read.Get<string>("sysName"));
    }

    /// <summary>The community is the target's, so a read with another is answered with silence, as a real agent's is.</summary>
    [ContainerFact]
    public async Task It_answers_its_own_community_and_no_other()
    {
        SnmpVariableSet values = SnmpVariableSet.From([new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("control-1"))], SnmpMib.Default);
        await using SnmpSimContainer control = await SnmpSimContainer.StartAsync(values, "lab-ro", TestContext.Current.CancellationToken);
        await using FathomContext context = FathomContext.From(new FathomConfiguration());

        SnmpVariableSet read = await context.Channels.Create(control.Target).ReadAsync(["sysName"], cancellationToken: TestContext.Current.CancellationToken);
        ISnmpChannel wrong = context.Channels.Create(control.Target with { Community = "public", Timeout = TimeSpan.FromMilliseconds(500), Retries = 0 });

        Assert.Equal("control-1", read.Get<string>("sysName"));
        await Assert.ThrowsAsync<SnmpUnreachableException>(async () => await wrong.ReadAsync(["sysName"], cancellationToken: TestContext.Current.CancellationToken));
    }
}
