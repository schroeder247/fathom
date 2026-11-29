// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;

namespace Fathom.Samples.Snippets.HowTo;

// docfx/articles/how-to/troubleshoot.md: what Fathom throws, logs and measures, and a fault without the device.
internal static class Troubleshoot
{
    public static async Task CatchTheFamilyAsync(ISnmpChannel channel, SnmpTarget target)
    {
        #region troubleshoot-catch-the-family
        try
        {
            await channel.ReadAsync(["sysName.0"]);
        }
        catch (SnmpException failure)
        {
            Console.WriteLine($"{target.Name}: {failure.GetType().Name}: {failure.Message}");
        }
        #endregion
    }

    public static async Task<SnmpTargetProbe> ProbeAsync(SnmpTarget target, ISnmpChannelFactory factory)
    {
        #region troubleshoot-probe
        SnmpTargetProbe probe = await SnmpProbe.ProbeAsync(target, factory);
        Console.WriteLine($"{probe.Target}: reachable={probe.Reachable} ({probe.PingRoundTrip}) answers={probe.Answers} ({probe.RoundTrip}) {probe.SysName}{probe.Error}");
        #endregion
        return probe;
    }

    public static async Task ReproduceAsync(ISnmpChannel channel, ISnmpChannelFactory factory)
    {
        #region troubleshoot-reproduce
        SnmpVariableSet set = await channel.SnapshotAsync("system");
        await using ISnmpListener replica = set.Serve();
        ISnmpChannel local = factory.Create(new SnmpTarget { Name = "replica", EndPoint = replica.EndPoint, Community = "public" });
        #endregion
    }

    public static SnmpPollStatus Status(FathomContext context)
    {
        #region troubleshoot-status
        SnmpPollStatus status = context.Status;
        Console.WriteLine($"{status.Answering}/{status.Polls} answering, {status.Broken} broken, last failure: {status.LastFailure}");
        #endregion
        return status;
    }
}
