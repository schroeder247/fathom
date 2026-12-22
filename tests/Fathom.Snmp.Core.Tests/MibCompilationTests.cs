// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Core.Tests.Compiled;
using Fathom.Snmp;
using Microsoft.Extensions.DependencyInjection;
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
            new Varbind(AcmeFanMib.AcmeFanAlarms.Oid.Concat(fan), SnmpValue.OctetString([0xC0, 0x40])),      // bits 0, 1 and 9
        ], SnmpMib.Default).Serve();
        using FathomContext context = FathomContext.From(new FathomConfiguration().Environment("lab", lab => lab.Target("fan-1", agent.EndPoint.ToString())));

        AcmeFanMib.Snapshot fans = await context.Environments.Targets["fan-1"].GetAsync<AcmeFanMib.Snapshot>();

        Assert.Equal("chassis-7", fans.AcmeFanChassis);
        Assert.Equal(4200u, fans.AcmeFanTable[(2, 5)].AcmeFanSpeed);
        Assert.Equal(2, fans.AcmeFanTable[(2, 5)].AcmeFanTray);                                     // decoded from the INDEX
        Assert.Equal(AcmeFanMib.AcmeFanHealthyValue.Failing, fans.AcmeFanHealthTable[(2, 5)].AcmeFanHealthy);
        Assert.Equal(AcmeFanMib.AcmeFanAlarmsValue.Overheat | AcmeFanMib.AcmeFanAlarmsValue.Stalled | AcmeFanMib.AcmeFanAlarmsValue.Noisy, fans.AcmeFanHealthTable[(2, 5)].AcmeFanAlarms);
    }

    /// <summary>
    /// A BITS column is a [Flags] enum from either generator -- the module's class and a declared
    /// <c>[MibTable]</c> row alike -- with member n at bit n, past the first octet too.
    /// </summary>
    [Fact]
    public void A_bits_column_is_a_flags_enum_from_either_generator()
    {
        Assert.True(typeof(AcmeFanMib.AcmeFanAlarmsValue).IsDefined(typeof(FlagsAttribute), inherit: false));
        Assert.True(typeof(AcmeFanHealthRow.AcmeFanAlarmsValue).IsDefined(typeof(FlagsAttribute), inherit: false));
        Assert.Equal(1UL << 9, (ulong)AcmeFanHealthRow.AcmeFanAlarmsValue.Noisy);
        Assert.Equal(typeof(AcmeFanHealthRow.AcmeFanAlarmsValue?), typeof(AcmeFanHealthRow).GetProperty(nameof(AcmeFanHealthRow.AcmeFanAlarms))!.PropertyType);
    }

    /// <summary>
    /// A column typed by a convention its module defines is that convention's type from either generator: the
    /// <c>[MibTable]</c> row read <c>SYNTAX AcmeFanMode</c> as text and made the column a string, where the module's
    /// class made it the enum.
    /// </summary>
    [Fact]
    public void A_column_typed_by_its_modules_convention_is_that_type_from_either_generator()
    {
        Type declared = Nullable.GetUnderlyingType(typeof(AcmeFanHealthRow).GetProperty("AcmeFanMode")!.PropertyType)!;
        Assert.True(declared.IsEnum);
        Assert.Equal(["Quiet", "Loud"], Enum.GetNames(declared));
        Assert.True(Nullable.GetUnderlyingType(typeof(AcmeFanMib.AcmeFanHealthEntry).GetProperty("AcmeFanMode")!.PropertyType)!.IsEnum);
    }

    /// <summary>
    /// The same module imported at runtime — <c>Import-SnmpMib</c>, <c>AddMibDirectory</c> — keeps what makes its
    /// tables typed: the INDEX, the AUGMENTS, and UNITS read from the right place despite the IMPORTS clause.
    /// </summary>
    [Fact]
    public void A_vendor_module_imported_at_runtime_keeps_its_index_and_units()
    {
        string text = File.ReadAllText(Path.Combine(Repository.Root, "tests", "Fathom.Snmp.Core.Tests", "Mibs", "ACME-FAN-MIB.mib"));
        Dictionary<string, MibNode> imported = SmiImporter.Import([("ACME-FAN-MIB.mib", text)], SnmpMib.Default).ToDictionary(node => node.Name);

        Assert.Equal(["acmeFanTray", "acmeFanSlot"], imported["acmeFanEntry"].Index.Select(index => index.Name));
        Assert.Equal("acmeFanEntry", imported["acmeFanHealthEntry"].Augments);
        Assert.Equal("rpm", imported["acmeFanSpeed"].Units);
    }

    /// <summary>
    /// <b>A compiled module is the nodes it registers.</b> The build placed every object to type it; the module
    /// object carries what it placed, so the same compile that types a read also names what arrives.
    /// </summary>
    [Fact]
    public void A_compiled_module_is_the_nodes_it_registers()
    {
        Dictionary<string, MibNode> nodes = AcmeFanMib.Module.ToDictionary(node => node.Name);

        MibNode speed = nodes["acmeFanSpeed"];
        Assert.Equal(Oid.Parse("1.3.6.1.4.1.99999.7.2.1.3"), speed.Oid);
        Assert.Equal("ACME-FAN-MIB", speed.Module);
        Assert.Equal(MibNodeKind.Column, speed.Kind);
        Assert.Equal(SmiType.Gauge32, speed.Syntax);
        Assert.Equal(SmiAccess.ReadOnly, speed.Access);
        Assert.Equal("rpm", speed.Units);
        Assert.Equal(["acmeFanTray", "acmeFanSlot"], nodes["acmeFanEntry"].Index.Select(index => index.Name));
        Assert.Equal("acmeFanEntry", nodes["acmeFanHealthEntry"].Augments);
        Assert.Equal([new SmiNamedNumber("ok", 1), new SmiNamedNumber("failing", 2)], nodes["acmeFanHealthy"].Enumeration);
        Assert.Equal(MibNodeKind.Notification, nodes["acmeFanFailed"].Kind);
        Assert.Equal(nodes.Count, AcmeFanMib.Module.Count);
    }

    /// <summary>
    /// <b>One model, two readers.</b> The module compiled by the build and the same file imported at run time agree on
    /// every fact a node holds but its DESCRIPTION, which the build does not carry: documentation is not what names or
    /// renders a value.
    /// </summary>
    [Fact]
    public void A_compiled_module_and_its_runtime_import_are_one_model()
    {
        string text = File.ReadAllText(Path.Combine(Repository.Root, "tests", "Fathom.Snmp.Core.Tests", "Mibs", "ACME-FAN-MIB.mib"));
        MibNode[] imported = [.. SmiImporter.Import([("ACME-FAN-MIB.mib", text)], SnmpMib.Default)];

        Assert.Equal(imported.Order().Select(Facts), AcmeFanMib.Module.Order().Select(Facts));
        // The convention an object names, where it names one: the importer also keeps a base type's own name.
        Assert.All(AcmeFanMib.Module.Where(node => node.SyntaxName is not null), node => Assert.Equal(imported.Single(i => i.Oid == node.Oid).SyntaxName, node.SyntaxName));
    }

    /// <summary>
    /// The modules the SDK ships compiled are the corpus they were compiled from, so folding one into
    /// <see cref="SnmpMib.Default"/> changes nothing: the merge law's "a module the node already names" case.
    /// </summary>
    [Fact]
    public void A_shipped_module_is_the_corpus_it_was_compiled_from()
    {
        Assert.NotEmpty(MibTypes.BuiltIn.Values);
        foreach (MibModuleReference module in MibTypes.BuiltIn.Values.Select(types => types.Module))
        {
            Assert.Equal(SnmpMib.Default.Modules[module.Name].Order().Select(FactsWithConvention), module.Order().Select(FactsWithConvention));
            SnmpMib folded = SnmpMib.Default.With(module);
            Assert.Equal(SnmpMib.Default.Select(FactsWithConvention), folded.Select(FactsWithConvention));
        }
    }

    /// <summary>
    /// <b>A hand-built channel names a walk from the compiled module alone.</b> No <c>.mib</c> on disk and no
    /// <c>Mibs:</c> entry: the standard corpus does not know ACME, and the module the build compiled is folded into it.
    /// </summary>
    [Fact]
    public async Task A_hand_built_channel_names_a_walk_from_a_compiled_module_with_no_mib_on_disk()
    {
        Oid fan = AcmeFanMib.AcmeFanEntry.Key(2, 5).Index;
        Assert.Equal("enterprises.99999.7.2.1.3.2.5", SnmpMib.Default.Describe(AcmeFanMib.AcmeFanSpeed.Oid.Concat(fan)));   // the corpus knows no ACME
        await using ISnmpListener agent = SnmpVariableSet.From(
        [
            new Varbind(AcmeFanMib.AcmeFanSpeed.Oid.Concat(fan), SnmpValue.Gauge32(4200)),
            new Varbind(AcmeFanMib.AcmeFanHealthy.Oid.Concat(fan), SnmpValue.Integer(2)),
        ], SnmpMib.Default).Serve();
        await using var exchange = new UdpSnmpExchange();
        await using var raw = new SnmpChannel(new SnmpTarget { Name = "fan-1", EndPoint = agent.EndPoint }, exchange, new BerSnmpCodec());

        ISnmpChannel channel = raw.WithMib(SnmpMib.Default.With(AcmeFanMib.Module));
        List<string> walked = [];
        await foreach (SnmpVariableSample sample in channel.WalkAsync(AcmeFanMib.AcmeFanTable)) walked.Add(sample.ToString());

        Assert.Equal(["acmeFanSpeed.2.5 = 4200"], walked);
        Assert.Equal(["acmeFanHealthy.2.5 = failing"], await channel.WalkAsync(AcmeFanMib.AcmeFanHealthTable).Select(sample => sample.ToString()).ToListAsync());
    }

    /// <summary>A typed watch needs no MIB, as a typed read does not: the handle says it is a table, on a channel and on a tree that know no ACME.</summary>
    [Fact]
    public async Task A_compiled_table_is_watched_where_no_mib_knows_it()
    {
        Oid fan = AcmeFanMib.AcmeFanEntry.Key(2, 5).Index;
        await using ISnmpListener agent = SnmpVariableSet.From([new Varbind(AcmeFanMib.AcmeFanSpeed.Oid.Concat(fan), SnmpValue.Gauge32(4200))], SnmpMib.Default).Serve();
        await using var exchange = new UdpSnmpExchange();
        await using var raw = new SnmpChannel(new SnmpTarget { Name = "fan-1", EndPoint = agent.EndPoint }, exchange, new BerSnmpCodec());
        await using FathomScope rack = FathomScope.Of("rack", [new FathomTargetNode(raw.Target, raw)]);

        foreach (ISnmpQueryable level in new ISnmpQueryable[] { raw, rack, rack["fan-1"] })
            Assert.Equal(4200u, (await level.Watch(AcmeFanMib.AcmeFanTable, TimeSpan.FromMilliseconds(100)).FirstAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)).Row.AcmeFanSpeed);
    }

    /// <summary>Every module the project was built with, in one line: the configuration's text then names them all.</summary>
    [Fact]
    public async Task One_line_gives_a_context_every_compiled_module()
    {
        Assert.Contains(Fathom.Mibs.CompiledMibs.All, module => module.Name == "ACME-FAN-MIB");
        Assert.Contains(Fathom.Mibs.CompiledMibs.All, module => module.Name == "ACME-CONF-MIB");
        Oid fan = AcmeFanMib.AcmeFanEntry.Key(2, 5).Index;
        await using ISnmpListener agent = SnmpVariableSet.From([new Varbind(AcmeFanMib.AcmeFanSpeed.Oid.Concat(fan), SnmpValue.Gauge32(4200))], SnmpMib.Default).Serve();
        await using FathomContext context = FathomContext.From(
            new FathomConfiguration().Environment("lab", lab => lab
                .Variable("acmeFanTable", fans => fans.WithInterval(TimeSpan.FromMilliseconds(100)))
                .Target("fan-1", agent.EndPoint.ToString())),
            services => services.AddSnmpMib(mib => mib.With(Fathom.Mibs.CompiledMibs.All)));

        Assert.Equal(4200u, (await context.Environments["lab"].Watch(AcmeFanMib.AcmeFanTable).FirstAsync(TestContext.Current.CancellationToken)).Row.AcmeFanSpeed);
    }

    /// <summary>A channel injected by a device's name speaks the names the container's MIB was given, as the factory's and the tree's do.</summary>
    [Fact]
    public async Task An_injected_channel_names_with_the_containers_mib()
    {
        await using ISnmpListener agent = SnmpVariableSet.From([new Varbind(AcmeFanMib.AcmeFanChassis.Instance.ToOid(), SnmpValue.OctetString("chassis-7"u8.ToArray()))], SnmpMib.Default).Serve();
        var services = new ServiceCollection();
        services.AddSnmpMib(mib => mib.With(Fathom.Mibs.CompiledMibs.All));
        services.AddSnmpTarget("fan-1", agent.EndPoint.ToString());
        await using ServiceProvider provider = services.BuildServiceProvider();

        var fan = provider.GetRequiredKeyedService<ISnmpChannel>("fan-1");

        Assert.Equal("chassis-7", (await fan.GetVariablesAsync(["acmeFanChassis"], cancellationToken: TestContext.Current.CancellationToken)).Get<string>("acmeFanChassis"));
    }

    /// <summary>
    /// A container composes a compiled module the way it composes anything else into its MIB: one configure delegate,
    /// and every name resolves both ways — a configuration, a shell or a plane's string predicate says
    /// <c>acmeFanSpeed.2.5</c> and means the cell.
    /// </summary>
    [Fact]
    public void A_container_composes_a_compiled_module_into_its_mib()
    {
        using FathomContext context = FathomContext.From(new FathomConfiguration(), services => services.AddSnmpMib(mib => mib.With(AcmeFanMib.Module)));

        SnmpMib mib = context.Services.GetRequiredService<SnmpMib>();

        Assert.True(mib.TryResolve("acmeFanSpeed.2.5", out Oid cell));
        Assert.Equal(AcmeFanMib.AcmeFanSpeed.Oid.Concat(Oid.Parse("2.5")), cell);
        Assert.Equal("acmeFanFailed", mib.Describe(Oid.Parse("1.3.6.1.4.1.99999.7.0.1")));
    }

    // Every fact a node holds that a reader of the module text decides, in one comparable line.
    private static string Facts(MibNode node)
        => $"{node.Name} {node.Oid} {node.Module} {node.Kind} {node.Syntax} {node.Access} {node.DisplayHint} {node.Units} "
            + $"[{string.Join(",", node.Enumeration.Select(n => $"{n.Name}={n.Value}"))}] [{string.Join(",", node.Index)}] {node.Augments}";

    private static string FactsWithConvention(MibNode node) => $"{Facts(node)} {node.SyntaxName}";
}
