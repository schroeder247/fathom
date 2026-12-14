// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom;

namespace Snippets.Tutorial;

// docfx/articles/tutorial/03-walk-and-tables.md: a walk is a stream of samples; a table is those samples shaped into rows.
internal static class WalkAndTables
{
    public static async Task WalkAsync(ISnmpChannel channel, SnmpMib mib)
    {
        #region tutorial-walk-and-tables-walk
        await foreach (SnmpVariableSample sample in channel.WalkAsync(mib.Reference("ifTable")))
            Console.WriteLine($"{sample.Object.Name} = {sample.Value}");

        int up = await channel.WalkAsync(mib.Reference("ifOperStatus")).CountAsync(sample => sample.Value.As<int>() == 1);
        Console.WriteLine($"interfaces up: {up}");
        #endregion
    }

    public static async Task TableAsync(ISnmpChannel channel, SnmpMib mib)
    {
        #region tutorial-walk-and-tables-table
        SnmpTable table = await channel.TableAsync("ifTable", mib);           // the walk and the shaping, one verb
        Console.WriteLine($"{table.Name}: {table.Count} rows; first ifDescr = {table[0]["ifDescr"].As<string>()}");
        #endregion
    }

    #region tutorial-walk-and-tables-row-type
    internal sealed record Interface(int Index, string Description, uint InOctets, bool Up) : IMibRowBound<Interface>
    {
        public static string Table => "ifTable";
        public static Interface Bind(SnmpRow row) => new(
            row.Get<int>("ifIndex"), row.Get<string>("ifDescr"), row.Get<uint>("ifInOctets"), row.Get<int>("ifOperStatus") is 1);
    }
    #endregion

    public static async Task RowsAsync(IFathomTargetNode core)
    {
        #region tutorial-walk-and-tables-rows
        IReadOnlyList<Interface> interfaces = await core.TableAsync<Interface>();
        foreach (Interface port in interfaces) Console.WriteLine($"{port.Description}: {port.InOctets} octets in, {(port.Up ? "up" : "down")}");
        #endregion
    }

    public static async Task DiffAsync(IFathomTargetNode core, FathomEnvironment environment)
    {
        #region tutorial-walk-and-tables-diff
        SnmpVariableSet before = await core.SnapshotAsync("system");
        SnmpVariableSet other = await environment.Scopes["dc-a"]["core-2"].SnapshotAsync("system");
        SnmpVariableDiff diff = before.Diff(other);
        foreach (SnmpVariableDelta change in diff.Changed) Console.WriteLine(change);
        #endregion
    }
}
