// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom;
using Fathom.Mibs;

namespace Snippets.Tutorial;

// docfx/articles/tutorial/04-walk-and-tables.md: a walk is a stream of samples; a table is those samples shaped into rows.
internal static class WalkAndTables
{
    public static IFathomTargetNode Start(FathomEnvironment environment)
    {
        #region tutorial-walk-and-tables-start
        IFathomTargetNode core = environment.Targets["core-1"];
        #endregion
        return core;
    }

    public static async Task WalkAsync(IFathomTargetNode core)
    {
        #region tutorial-walk-and-tables-walk
        await foreach (SnmpVariableSample sample in core.WalkAsync("ifTable"))
            Console.WriteLine($"{sample.Object.Name} = {sample.Value}");

        int up = await core.WalkAsync("ifOperStatus").CountAsync(sample => sample.Value == 1);
        Console.WriteLine($"interfaces up: {up}");
        #endregion
    }

    public static async Task TableAsync(IFathomTargetNode core)
    {
        #region tutorial-walk-and-tables-table
        SnmpTable table = await core.GetTableAsync("ifTable");                   // the walk and the shaping, one verb
        Console.WriteLine($"{table.Name}: {table.Count} rows; first ifDescr = {table[0]["ifDescr"].As<string>()}");
        #endregion
    }

    public static async Task TypedTableAsync(IFathomTargetNode core)
    {
        #region tutorial-walk-and-tables-typed
        IReadOnlyDictionary<int, IfMib.IfEntry> interfaces = await core.GetAsync(IfMib.IfTable);
        foreach ((int index, IfMib.IfEntry entry) in interfaces)
            Console.WriteLine($"{index}: {entry.IfDescr} is {entry.IfOperStatus}, {entry.IfInOctets} octets in");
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
        IReadOnlyList<Interface> ports = await core.GetTableAsync<Interface>();
        foreach (Interface port in ports) Console.WriteLine($"{port.Description}: {port.InOctets} octets in, {(port.Up ? "up" : "down")}");
        #endregion
    }

    public static async Task DiffAsync(IFathomTargetNode core, FathomEnvironment environment)
    {
        #region tutorial-walk-and-tables-diff
        SnmpVariableSet before = await core.GetSubtreeAsync("system");
        SnmpVariableSet other = await environment.Scopes["dc-a"]["core-2"].GetSubtreeAsync("system");
        SnmpVariableDiff diff = before.Diff(other);
        foreach (SnmpVariableDelta change in diff.Changed) Console.WriteLine(change);
        #endregion
    }
}
