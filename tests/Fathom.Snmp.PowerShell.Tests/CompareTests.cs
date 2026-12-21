// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using Fathom.Snmp;
using Xunit;

namespace Fathom.PowerShell.Tests;

/// <summary>
/// <b>Two reads of several devices compare device by device.</b> A before and an after of two switches each folded
/// into one instant keyed by OID, so which device's value stood for an object depended on arrival order, and the
/// comparison reported drift between one switch's location and the other's with nothing changed (beta PS-002).
/// </summary>
public sealed class CompareTests : IDisposable
{
    private static readonly Oid SysName = Oid.Parse("1.3.6.1.2.1.1.5.0");
    private static readonly Oid SysLocation = Oid.Parse("1.3.6.1.2.1.1.6.0");
    private readonly Runspace _runspace;

    public CompareTests()
    {
        InitialSessionState state = InitialSessionState.CreateDefault();
        state.ImportPSModule(Path.Combine(Path.GetDirectoryName(typeof(GetSnmpValueCommand).Assembly.Location)!, "Fathom.Snmp.psd1"));
        _runspace = RunspaceFactory.CreateRunspace(state);
        _runspace.Open();
    }

    public void Dispose() => _runspace.Dispose();

    private static SnmpVariableSample Read(string target, Oid oid, string value)
        => new SnmpVariableSample(oid, SnmpValue.OctetString(System.Text.Encoding.UTF8.GetBytes(value)), DateTimeOffset.UnixEpoch) { Target = target }
            .Deserialized(SnmpMib.Default);

    private List<PSObject> Compare(SnmpVariableSample[] reference, SnmpVariableSample[] difference)
    {
        using var shell = System.Management.Automation.PowerShell.Create();
        shell.Runspace = _runspace;
        shell.AddScript("param($r, $d) Compare-SnmpValue -ReferenceObject $r -DifferenceObject $d -IncludeEqual -Context (New-FathomContext)")
            .AddArgument(reference).AddArgument(difference);
        List<PSObject> rows = [.. shell.Invoke()];
        Assert.False(shell.HadErrors, string.Join("; ", shell.Streams.Error.Select(e => e.ToString())));
        return rows;
    }

    [Fact]
    public void Two_devices_read_twice_compare_each_with_itself()
    {
        SnmpVariableSample[] before =
        [
            Read("core-1", SysName, "core-1"), Read("core-2", SysName, "core-2"),
            Read("core-2", SysLocation, "dc-a, rack 6"), Read("core-1", SysLocation, "dc-a, rack 5"),
        ];
        SnmpVariableSample[] after =                       // the same reads, arriving in another order
        [
            Read("core-2", SysLocation, "dc-a, rack 6"), Read("core-1", SysName, "core-1"),
            Read("core-1", SysLocation, "dc-a, rack 5"), Read("core-2", SysName, "core-2"),
        ];

        List<PSObject> rows = Compare(before, after);

        Assert.Equal(4, rows.Count);
        Assert.All(rows, row => Assert.Equal("==", row.Properties["SideIndicator"].Value));
        Assert.Equal(["core-1", "core-1", "core-2", "core-2"], rows.Select(row => (string)row.Properties["Target"].Value));
        Assert.Equal("Fathom.SnmpValueDifference#ByTarget", rows[0].TypeNames[0]);
    }

    [Fact]
    public void A_change_on_one_of_two_devices_is_reported_against_that_device()
    {
        SnmpVariableSample[] before = [Read("core-1", SysLocation, "dc-a, rack 5"), Read("core-2", SysLocation, "dc-a, rack 6")];
        SnmpVariableSample[] after = [Read("core-2", SysLocation, "dc-a, rack 9"), Read("core-1", SysLocation, "dc-a, rack 5")];

        PSObject changed = Assert.Single(Compare(before, after), row => (string)row.Properties["SideIndicator"].Value == "<>");

        Assert.Equal(("core-2", "dc-a, rack 6", "dc-a, rack 9"),
            ((string)changed.Properties["Target"].Value, changed.Properties["Reference"].Value?.ToString(), changed.Properties["Difference"].Value?.ToString()));
    }

    [Fact]
    public void One_device_against_another_is_still_one_comparison()
    {
        List<PSObject> rows = Compare([Read("core-1", SysName, "core-1")], [Read("core-2", SysName, "core-2")]);

        PSObject row = Assert.Single(rows);
        Assert.Equal("<>", row.Properties["SideIndicator"].Value);
        Assert.Null(row.Properties["Target"]);
    }
}
