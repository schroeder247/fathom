// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Core.Tests.Compiled;
using Fathom.Snmp;
using Xunit;

[assembly: Fathom.MibModules(Namespace = "Fathom.Core.Tests.Compiled")]

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A MIB directory compiles.</b> The project hands its <c>.mib</c> files to the compiler and asks once, with
/// <c>[assembly: MibModules]</c>; every module in them becomes a class with no declaration of its own. Here a
/// vendor's ACME-FAN-MIB — a scalar, a table indexed by two columns, and a table that AUGMENTS it — is
/// <c>AcmeFanMib</c>: handles, rows, typed keys and a <c>Snapshot</c>, all from the module's text.
/// </summary>
public sealed class MibCompilationTests
{
    [Fact]
    public void A_vendor_module_in_the_directory_is_a_class_with_typed_keys()
    {
        Assert.Equal("acmeFanTable", AcmeFanMib.AcmeFanTable.Name);
        Assert.Equal("rpm", AcmeFanMib.AcmeFanSpeed.Units);
        Assert.Equal("2.5", AcmeFanMib.AcmeFanEntry.Key(acmeFanTray: 2, acmeFanSlot: 5).ToString());      // INDEX { tray, slot }
        Assert.Equal("2.5", AcmeFanMib.AcmeFanHealthEntry.Key(acmeFanTray: 2, acmeFanSlot: 5).ToString()); // AUGMENTS: the same INDEX
    }

    [Fact]
    public async Task A_compiled_vendor_module_reads_into_its_snapshot()
    {
        Oid fan = AcmeFanMib.AcmeFanEntry.Key(2, 5).Index;
        await using ISnmpListener agent = SnmpVariableSet.From(
        [
            new Varbind(AcmeFanMib.AcmeFanChassis.Instance.ToOid(), SnmpValue.OctetString("chassis-7"u8.ToArray())),
            new Varbind(AcmeFanMib.AcmeFanSpeed.Oid.Concat(fan), SnmpValue.Gauge32(4200)),
            new Varbind(AcmeFanMib.AcmeFanHealthy.Oid.Concat(fan), SnmpValue.Integer(2)),
        ], SnmpMib.Default).Serve();
        using FathomContext context = FathomContext.From(new FathomConfiguration().Environment("lab", lab => lab.Target("fan-1", agent.EndPoint.ToString())));

        AcmeFanMib.Snapshot fans = await context.Environments.Targets["fan-1"].SnapshotAsync<AcmeFanMib.Snapshot>();

        Assert.Equal("chassis-7", fans.AcmeFanChassis);
        Assert.Equal(4200u, fans.AcmeFanTable[(2, 5)].AcmeFanSpeed);
        Assert.Equal(2, fans.AcmeFanTable[(2, 5)].AcmeFanTray);                                     // decoded from the INDEX
        Assert.Equal(AcmeFanMib.AcmeFanHealthyValue.Failing, fans.AcmeFanHealthTable[(2, 5)].AcmeFanHealthy);
    }

    /// <summary>
    /// The same module imported at runtime — <c>Import-SnmpMib</c>, <c>AddMibDirectory</c> — keeps what makes its
    /// tables typed: the INDEX, the AUGMENTS, and UNITS read from the right place despite the IMPORTS clause.
    /// </summary>
    [Fact]
    public void A_vendor_module_imported_at_runtime_keeps_its_index_and_units()
    {
        string text = File.ReadAllText(Path.Combine(Repository.Root, "tests", "Fathom.Core.Tests", "Mibs", "ACME-FAN-MIB.mib"));
        Dictionary<string, MibNode> imported = SmiImporter.Import([("ACME-FAN-MIB.mib", text)], SnmpMib.Default).ToDictionary(node => node.Name);

        Assert.Equal(["acmeFanTray", "acmeFanSlot"], imported["acmeFanEntry"].Index.Select(index => index.Name));
        Assert.Equal("acmeFanEntry", imported["acmeFanHealthEntry"].Augments);
        Assert.Equal("rpm", imported["acmeFanSpeed"].Units);
    }
}
