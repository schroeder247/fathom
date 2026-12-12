// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Mibs;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A name means every instance it names.</b> The MIB says what <c>sysName</c> is — a scalar, whose one instance is
/// <c>sysName.0</c> (RFC 2578 §7.1.12) — and what <c>ifDescr</c> is — a column, whose instances are its rows. Every
/// caller had to say <c>.0</c> anyway, because a name resolved to the object type's own OID and the read asked the
/// agent for exactly that, which it rightly answered <c>noSuchInstance</c>; a configured watch of <c>ifTable</c>, as
/// the documentation shows it, polled <c>noSuchObject</c> every interval. The MIB-aware channel now asks for what a
/// name means: a scalar's instance in the one GET, anything with instances beneath it walked, and an instance exactly
/// as written.
/// </summary>
public sealed class InstanceNamingTests
{
    private static SnmpVariableSet Served() =>
        SnmpVariableSet.From(new SnmpV2Mib.SystemGroup { SysDescr = "a served switch", SysName = "core-1", SysLocation = "dc-a", SysUpTime = TimeSpan.FromMinutes(1) })
            .With(SnmpVariableSet.From(
            [
                new IfMib.IfEntry { Index = Oid.Parse("1", null), IfIndex = 1, IfDescr = "eth0", IfOperStatus = IfMib.IfOperStatusValue.Up },
                new IfMib.IfEntry { Index = Oid.Parse("2", null), IfIndex = 2, IfDescr = "eth1", IfOperStatus = IfMib.IfOperStatusValue.Down },
            ]));

    private static async Task<List<SnmpVariableSample>> ReadAsync(ISnmpListener agent, params string[] names)
    {
        await using var exchange = new UdpSnmpExchange();
        await using ISnmpChannel channel = new SnmpChannel(
            new SnmpTarget { Name = "core-1", EndPoint = agent.EndPoint, Timeout = TimeSpan.FromSeconds(10), Retries = 0 }, exchange, new BerSnmpCodec())
            .WithMib(SnmpMib.Default);
        return await channel.GetAsync([.. names.Select(name => new SnmpObjectReference(name))], TestContext.Current.CancellationToken)
            .ToListAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task A_scalars_name_reads_its_one_instance()
    {
        await using ISnmpListener agent = Served().Serve();

        List<SnmpVariableSample> read = await ReadAsync(agent, "sysName", "sysDescr");

        Assert.Equal(["sysName.0", "sysDescr.0"], read.Select(sample => sample.Object.Name));
        Assert.Equal("core-1", read[0].Value.ToString());
        Assert.DoesNotContain(read, sample => sample.Value.IsException);
    }

    /// <summary>
    /// <b>An expression names a scalar as a person does.</b> The screen shows <c>sysName</c> for the scalar's one instance,
    /// so <c>Object.Name == "sysName"</c> holds for the reading <c>sysName.0</c>, as the instance itself does, whichever way
    /// round and written as text or as a lambda. A column's bare name still names no one reading: which row is the
    /// reading's.
    /// </summary>
    [Fact]
    public async Task An_expression_names_a_scalar_by_its_bare_name()
    {
        await using ISnmpListener agent = Served().Serve();
        List<SnmpVariableSample> read = await ReadAsync(agent, "sysName", "sysDescr", "ifOperStatus");
        string[] Kept(Func<SnmpVariableSample, bool> predicate) => [.. read.Where(predicate).Select(sample => sample.Object.Name)];

        Assert.Equal(["sysName.0"], Kept(FathomPredicates.Compile("Object.Name == \"sysName\"")));
        Assert.Equal(["sysName.0"], Kept(FathomPredicates.Compile("Object.Name == \"sysName.0\"")));
        Assert.Equal(["sysName.0"], Kept(FathomPredicates.Compile("\"sysName\" == Object.Name")));
        Assert.Equal(["sysName.0"], Kept(FathomPredicates.Compile(sample => sample.Object.Name == "sysName")));
        Assert.Equal(["sysDescr.0", "ifOperStatus.1", "ifOperStatus.2"], Kept(FathomPredicates.Compile("Object.Name != \"sysName\"")));
        Assert.Empty(Kept(FathomPredicates.Compile("Object.Name == \"ifOperStatus\"")));
        Assert.Equal(["ifOperStatus.2"], Kept(FathomPredicates.Compile("Object.Name == \"ifOperStatus.2\"")));
    }

    /// <summary>
    /// A scalar's instance another module names: DISMAN-EVENT-MIB defines <c>sysUpTimeInstance</c> at <c>sysUpTime.0</c>,
    /// so the reading is named that; <c>sysUpTime</c>, <c>sysUpTime.0</c> and the instance's own name all name it.
    /// </summary>
    [Fact]
    public async Task A_scalar_named_by_another_module_at_its_instance_is_still_the_scalar()
    {
        await using ISnmpListener agent = Served().Serve();
        SnmpVariableSample uptime = Assert.Single(await ReadAsync(agent, "sysUpTime"));

        Assert.Equal("sysUpTimeInstance", uptime.Object.Name);
        Assert.True(uptime.Definition!.IsScalarInstance(uptime.Object.Oid));
        Assert.All(["sysUpTime", "sysUpTime.0", "sysUpTimeInstance"], name => Assert.True(FathomPredicates.Compile($"Object.Name == \"{name}\"")(uptime), name));
        Assert.False(FathomPredicates.Compile("Object.Name == \"sysName\"")(uptime));
    }

    /// <summary>A query that names a scalar bare asks for it and keeps its reading, as the documentation writes one.</summary>
    [Fact]
    public async Task A_query_that_names_a_scalar_bare_keeps_its_reading()
    {
        await using ISnmpListener agent = Served().Serve();
        await using var exchange = new UdpSnmpExchange();
        await using ISnmpChannel channel = new SnmpChannel(
            new SnmpTarget { Name = "core-1", EndPoint = agent.EndPoint, Timeout = TimeSpan.FromSeconds(10), Retries = 0 }, exchange, new BerSnmpCodec())
            .WithMib(SnmpMib.Default);

        List<SnmpVariableSample> kept = await FathomQuery.Over(channel).Where("Object.Name == \"sysDescr\"").ToListAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["sysDescr.0 = a served switch"], kept.Select(sample => $"{sample.Object.Name} = {sample.Value}"));
    }

    [Fact]
    public async Task A_columns_name_reads_every_row()
    {
        await using ISnmpListener agent = Served().Serve();

        List<SnmpVariableSample> read = await ReadAsync(agent, "ifDescr");

        Assert.Equal(["ifDescr.1 = eth0", "ifDescr.2 = eth1"], read.Select(sample => $"{sample.Object.Name} = {sample.Value}"));
    }

    [Fact]
    public async Task A_tables_and_a_groups_name_read_what_they_name()
    {
        await using ISnmpListener agent = Served().Serve();

        List<SnmpVariableSample> table = await ReadAsync(agent, "ifTable");
        List<SnmpVariableSample> group = await ReadAsync(agent, "system");

        Assert.Contains(table, sample => sample.Object.Name == "ifDescr.2");
        Assert.Contains(table, sample => sample.Object.Name == "ifOperStatus.1");
        Assert.Contains(group, sample => sample.Object.Name == "sysName.0");
        Assert.Contains(group, sample => sample.Object.Name == "sysDescr.0");
        Assert.DoesNotContain(table.Concat(group), sample => sample.Value.IsException);
    }

    [Fact]
    public async Task An_instance_is_read_exactly_as_written_beside_names_that_are_not()
    {
        await using ISnmpListener agent = Served().Serve();

        List<SnmpVariableSample> exact = await ReadAsync(agent, "sysName.0", "ifDescr.2");
        List<SnmpVariableSample> mixed = await ReadAsync(agent, "sysName", "ifDescr", "sysDescr.0");

        Assert.Equal(["sysName.0", "ifDescr.2"], exact.Select(sample => sample.Object.Name));
        Assert.Equal(["ifDescr.1", "ifDescr.2", "sysDescr.0", "sysName.0"], mixed.Select(sample => sample.Object.Name).Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// An instance a module names is still an instance: DISMAN-EVENT-MIB registers <c>sysUpTime.0</c> as
    /// <c>sysUpTimeInstance</c>, a plain OID with nothing beneath it, so it is read in the one GET, in its place —
    /// not walked as if it were a branch, which cost a round trip and moved it to the end.
    /// </summary>
    [Fact]
    public async Task An_instance_a_module_names_is_read_in_its_place()
    {
        await using ISnmpListener agent = Served().Serve();

        List<SnmpVariableSample> read = await ReadAsync(agent, "sysName.0", "sysUpTime.0", "sysDescr.0");

        Assert.Equal(["sysName.0", "sysUpTimeInstance", "sysDescr.0"], read.Select(sample => sample.Object.Name));
    }

    /// <summary>
    /// What was read by name is looked up by the same name: a scalar's bare name finds its one instance in the set, so
    /// <c>Get&lt;string&gt;("sysName")</c> after a read of <c>sysName</c>, and <c>sysName.0</c> still finds it too.
    /// </summary>
    [Fact]
    public async Task A_read_by_name_is_looked_up_by_the_same_name()
    {
        await using ISnmpListener agent = Served().Serve();
        SnmpVariableSet set = SnmpVariableSet.From(await ReadAsync(agent, "sysName", "ifDescr"));

        Assert.Equal("core-1", set.Get<string>("sysName"));
        Assert.Equal("core-1", set.Get<string>("sysName.0"));
        Assert.Equal("eth1", set.Get<string>("ifDescr.2"));
        Assert.False(set.TryGetValue("ifDescr", out _));                 // a column has many instances: say which row
    }

    /// <summary>A write names what it writes as a read does: a SET of <c>sysLocation</c> writes <c>sysLocation.0</c>.</summary>
    [Fact]
    public async Task A_scalars_name_is_written_at_its_one_instance()
    {
        await using ISnmpListener agent = Served().Serve(community: "public", writeCommunity: "private");
        await using var exchange = new UdpSnmpExchange();
        await using ISnmpChannel writer = new SnmpChannel(
            new SnmpTarget { Name = "core-1", EndPoint = agent.EndPoint, Community = "private", Timeout = TimeSpan.FromSeconds(10), Retries = 0 }, exchange, new BerSnmpCodec())
            .WithMib(SnmpMib.Default);

        await writer.SetAsync([new Varbind(SnmpMib.Default["sysLocation"].Oid, SnmpValue.OctetString("rack 4"u8.ToArray()))], TestContext.Current.CancellationToken)
            .ToListAsync(TestContext.Current.CancellationToken);

        List<SnmpVariableSample> read = await ReadAsync(agent, "sysLocation");
        Assert.Equal("rack 4", Assert.Single(read).Value.ToString());
    }

    /// <summary>
    /// What a write changes, named before it is sent — what a confirmation shows: a scalar's name its one instance, an
    /// instance itself, and a column, which names no one instance, as given.
    /// </summary>
    [Fact]
    public void A_write_names_the_instance_it_changes()
    {
        SnmpMib mib = SnmpMib.Default;

        Assert.Equal("sysLocation.0", mib.Instance(new SnmpObjectReference("sysLocation")).Name);
        Assert.Equal(Oid.Parse("1.3.6.1.2.1.1.6.0", null), mib.Instance(new SnmpObjectReference("sysLocation")).Oid);
        Assert.Equal(Oid.Parse("1.3.6.1.2.1.2.2.1.7.3", null), mib.Instance(new SnmpObjectReference("ifAdminStatus.3")).Oid);
        Assert.Equal(Oid.Parse("1.3.6.1.2.1.1.6.0", null), mib.Instance(new SnmpObjectReference("sysLocation.0")).Oid);
        Assert.Equal(mib["ifAdminStatus"].Oid, mib.Instance(new SnmpObjectReference("ifAdminStatus")).Oid);
    }

    /// <summary>
    /// A twin answers names as the device it stands in for would be read: it resolves them by its own MIB, so a name
    /// means there what it means on a channel — <c>sysName</c> its one instance, <c>ifDescr</c> every row.
    /// </summary>
    [Fact]
    public async Task A_twin_answers_a_name_with_every_instance_it_names()
    {
        SnmpTwin twin = SnmpTwin.From(Served());

        List<SnmpVariableSample> read = await twin.GetAsync(["sysName", "ifDescr", "sysDescr.0"], TestContext.Current.CancellationToken)
            .ToListAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["sysName.0 = core-1", "sysDescr.0 = a served switch", "ifDescr.1 = eth0", "ifDescr.2 = eth1"],
            read.Select(sample => $"{sample.Object.Name} = {sample.Value}"));
    }

    /// <summary>
    /// A target that knows its MIB reads names by it whatever source it was built over — a twin, or a stand-in that
    /// answers only the exact OIDs it holds — in a read and in a poll alike, as recipe 23 builds one.
    /// </summary>
    [Fact]
    public async Task A_target_that_knows_its_mib_reads_names_over_any_source()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        SnmpTwin twin = SnmpTwin.From(Served());
        await using var overTwin = new FathomTargetNode(twin.Target, twin, mib: SnmpMib.Default);
        await using var overLiteral = new FathomTargetNode(twin.Target, new Literal(Served()), mib: SnmpMib.Default);

        foreach (FathomTargetNode node in new[] { overTwin, overLiteral })
        {
            List<SnmpVariableSample> read = await node.GetAsync(["sysName", "ifDescr"], cancellationToken).ToListAsync(cancellationToken);
            Assert.Equal(["sysName.0 = core-1", "ifDescr.1 = eth0", "ifDescr.2 = eth1"], read.Select(sample => $"{sample.Object.Name} = {sample.Value}"));

            await using FathomMonitor watch = node.Observe(new FathomPollPlan(["sysName"], TimeSpan.FromMilliseconds(50)));
            SnmpVariableSample polled = await watch.FirstAsync(cancellationToken);
            Assert.Equal("sysName.0 = core-1", $"{polled.Object.Name} = {polled.Value}");
        }
    }

    // A source that knows no names: exactly the OIDs it holds, and a walk by prefix.
    private sealed class Literal(SnmpVariableSet values) : ISnmpQueryable
    {
        private readonly Dictionary<Oid, SnmpValue> _held = values.ToDictionary();

        public async IAsyncEnumerable<SnmpVariableSample> GetAsync(
            IReadOnlyList<SnmpObjectReference> objects, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (SnmpObjectReference asked in objects)
            {
                await Task.Yield();
                yield return _held.TryGetValue(asked.Oid, out SnmpValue found)
                    ? new SnmpVariableSample(asked.Oid, found, DateTimeOffset.UnixEpoch)
                    : new SnmpVariableSample(asked, SnmpValue.Exception(SmiType.NoSuchObject), DateTimeOffset.UnixEpoch);
            }
        }

        public async IAsyncEnumerable<SnmpVariableSample> WalkAsync(
            SnmpObjectReference root, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (KeyValuePair<Oid, SnmpValue> entry in _held.Where(entry => entry.Key.StartsWith(root.Oid)).OrderBy(entry => entry.Key))
            {
                await Task.Yield();
                yield return new SnmpVariableSample(entry.Key, entry.Value, DateTimeOffset.UnixEpoch);
            }
        }
    }

    /// <summary>The documentation's own watch, end to end: names in the configuration, values on the plane.</summary>
    [Fact]
    public async Task A_configured_watch_of_bare_names_polls_their_values()
    {
        await using ISnmpListener agent = Served().Serve();
        await using FathomContext context = FathomContext.From(new FathomConfiguration()
            .Environment("lab", lab => lab.Target("core-1", agent.EndPoint.ToString()))
            .Watch("bare", watch => watch.WithObjects("sysName", "ifDescr", "ifTable").WithInterval(TimeSpan.FromSeconds(1))));
        await context.StartAsync(TestContext.Current.CancellationToken);

        using var patience = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        patience.CancelAfter(TimeSpan.FromSeconds(30));
        var seen = new List<SnmpVariableSample>();
        await foreach (SnmpVariableSample sample in context.Plane!.WithCancellation(patience.Token))
        {
            seen.Add(sample);
            if (seen.Any(s => s.Object.Name == "sysName.0") && seen.Any(s => s.Object.Name == "ifDescr.2") && seen.Any(s => s.Object.Name == "ifOperStatus.2")) break;
        }

        Assert.DoesNotContain(seen, sample => sample.Value.IsException);
    }
}
