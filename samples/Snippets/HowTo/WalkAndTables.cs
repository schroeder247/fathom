// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom;
namespace Snippets.HowTo;

// docfx/articles/how-to/walk-and-tables.md: a walk, a table, a typed row, and the walk across every target.
internal static class WalkAndTables
{
    public static async Task WalkAsync(ISnmpChannel channel, SnmpMib mib)
    {
        #region walk-and-tables-walk
        await foreach (SnmpVariableSample cell in channel.WalkAsync(mib.Reference("ifTable")))
            Console.WriteLine($"{cell.Object.Name} = {cell.Value}");
        #endregion
    }

    public static async Task<int> FilterAsync(ISnmpChannel channel, SnmpMib mib)
    {
        #region walk-and-tables-filter
        int up = await channel.WalkAsync(mib.Reference("ifOperStatus")).CountAsync(cell => cell.Value.As<int>() == 1);
        #endregion
        return up;
    }

    public static async Task<SnmpTable> TableAsync(ISnmpChannel channel)
    {
        #region walk-and-tables-table
        SnmpTable table = await channel.TableAsync("ifTable");

        Console.WriteLine($"{table.Name}: {table.Count} rows");
        foreach (SnmpRow row in table)
            Console.WriteLine($"{row["ifDescr"].As<string>()}: {row["ifInOctets"].As<uint>()} octets in");
        #endregion
        return table;
    }

    #region walk-and-tables-row-type
    private sealed record Interface(int Index, string Description, uint InOctets, bool Up) : IMibRowBound<Interface>
    {
        public static string Table => "ifTable";

        public static Interface Bind(SnmpRow row) => new(
            row.Get<int>("ifIndex"),
            row.Get<string>("ifDescr"),
            row.Get<uint>("ifInOctets"),
            row.Get<int>("ifOperStatus") is 1);
    }
    #endregion

    public static async Task TypedRowsAsync(ISnmpChannel channel)
    {
        #region walk-and-tables-typed-rows
        IReadOnlyList<Interface> interfaces = await channel.TableAsync<Interface>();
        foreach (Interface iface in interfaces)
            Console.WriteLine($"{iface.Description}: {iface.InOctets} octets in, {(iface.Up ? "up" : "down")}");
        #endregion
    }

    public static async Task EveryTargetAsync(FathomContext context)
    {
        #region walk-and-tables-every-target
        await foreach (var device in context.Environments.WalkAsync("ifTable").GroupBy(cell => cell.Target))
            Console.WriteLine($"{device.Key}: {device.Count()} cells");
        #endregion
    }
}
