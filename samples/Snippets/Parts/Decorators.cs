// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom;
using Fathom.Snmp;

namespace Snippets.Parts;

// docfx/articles/parts/04-decorators.md: what a channel does, changed by wrapping it.
internal static class Decorators
{
    public static async Task BuiltInAsync(SnmpEngine engine, SnmpTarget target)
    {
        #region parts-decorators-built-in
        await using ISnmpChannel careful = engine.CreateChannel(target)
            .WithMib(SnmpMib.Default)
            .WithinSubtree("system")
            .AsReadOnly();

        Console.WriteLine((await careful.GetVariablesAsync(["sysName"])).Get<string>("sysName"));
        try
        {
            await careful.GetVariablesAsync(["ifNumber"]);
        }
        catch (SnmpRefusedException refused)
        {
            Console.WriteLine(refused.Message);
        }
        #endregion
    }

    #region parts-decorators-type
    public sealed class Counted(ISnmpChannel inner) : SnmpChannelDecorator(inner)
    {
        public int Requests { get; private set; }

        public override IAsyncEnumerable<SnmpVariableSample> GetAsync(
            IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken = default)
        {
            Requests++;
            return base.GetAsync(objects, cancellationToken);
        }
    }
    #endregion

    public static async Task CountedAsync(SnmpEngine engine, SnmpTarget target)
    {
        #region parts-decorators-use
        await using var counted = new Counted(engine.CreateChannel(target).WithMib(SnmpMib.Default));
        await counted.GetVariablesAsync(["sysName", "sysUpTime"]);
        await counted.GetVariablesAsync(["ifNumber"]);
        Console.WriteLine(counted.Requests);
        #endregion
    }
}
