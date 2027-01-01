// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom;
using Fathom.Snmp;

namespace Snippets.Parts;

// docfx/articles/parts/02-engine-and-channel.md: one engine per process, a cheap channel per target.
internal static class EngineAndChannel
{
    public static async Task ReadAsync(SnmpTarget target)
    {
        #region parts-engine
        await using var engine = new SnmpEngine();
        await using ISnmpChannel rawChannel = engine.CreateChannel(target);

        SnmpVariableSet read = await rawChannel.GetVariablesAsync(["1.3.6.1.2.1.1.5.0"]);
        Console.WriteLine(read.Get<string>("1.3.6.1.2.1.1.5.0"));
        #endregion
    }

    public static async Task NamesAsync(SnmpEngine engine, SnmpTarget target)
    {
        #region parts-engine-names
        await using ISnmpChannel channel = engine.CreateChannel(target).WithMib(SnmpMib.Default);

        SnmpVariableSet named = await channel.GetVariablesAsync(["sysName", "ifNumber"]);
        Console.WriteLine($"{named.Get<string>("sysName")} has {named.Get<int>("ifNumber")} interfaces");
        #endregion
    }

    public static async Task WalkAsync(ISnmpChannel channel)
    {
        #region parts-engine-walk
        await foreach (SnmpVariableSample sample in channel.WalkAsync("ifDescr"))
            Console.WriteLine(sample);
        #endregion
    }
}
