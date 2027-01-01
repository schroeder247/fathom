// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom;
using Fathom.Mibs;
using Fathom.Snmp;

namespace Snippets.Concepts;

// docfx/articles/concepts/every-level.md: one set of verbs, from one channel to a whole environment.
internal static class EveryLevel
{
    public static async Task ChannelAsync()
    {
        #region every-level-channel
        await using var engine = new SnmpEngine();
        await using ISnmpChannel channel = engine.CreateChannel(new SnmpTarget { Name = "core-1", EndPoint = IPEndPoint.Parse("10.0.0.1:161"), Community = "private" });

        string name = await channel.GetAsync(SnmpV2Mib.SysName);                                        // one device answers a value
        string held = await channel.SetAsync(SnmpV2Mib.SysContact, "noc@example.net");                  // SET response. Read separately to check current state.
        await foreach (SnmpRowSample<IfMib.IfEntry> port in channel.Watch(IfMib.IfTable, TimeSpan.FromSeconds(30)))
            Console.WriteLine($"{port.Row.IfDescr} is {port.Row.IfOperStatus}");
        #endregion
        Console.WriteLine(name + held);
    }

    public static async Task EnvironmentAsync(FathomHost fathom)
    {
        #region every-level-environment
        FathomEnvironment site = fathom.Environments["lab"];

        IReadOnlyDictionary<string, string> names = await site.GetAsync(SnmpV2Mib.SysName);              // every device beneath, by its name
        try
        {
            await site.SetAsync(SnmpV2Mib.SysContact, "noc@example.net");
        }
        catch (FathomSetException partly)                                                                // some took it, some did not: which, and why
        {
            foreach ((string device, Exception why) in partly.Failures) Console.WriteLine($"{device}: {why.Message}");
        }

        await foreach (SnmpRowSample<IfMib.IfEntry> port in site.Watch(IfMib.IfTable))                   // the poll its Variables declare
            Console.WriteLine($"{port.Target} {port.Row.IfDescr} is {port.Row.IfOperStatus}");
        #endregion
        Console.WriteLine(names.Count);
    }

    public static async Task ByHandAsync(ISnmpChannel core1, ISnmpChannel core2)
    {
        // CA2000 cannot follow a node into a collection expression; the scope disposes the nodes it is given.
#pragma warning disable CA2000
        #region every-level-by-hand
        await using FathomScope dallas = FathomScope.Of("dallas", [new FathomTargetNode(core1.Target, core1), new FathomTargetNode(core2.Target, core2)]);

        IReadOnlyDictionary<string, string> names = await dallas.GetAsync(SnmpV2Mib.SysName);
        IFathomScope readOnly = dallas.AsReadOnly();                                                     // holds for both devices, and for clients they mint
        #endregion
#pragma warning restore CA2000
        Console.WriteLine(names.Count + readOnly.Count);
    }
}
