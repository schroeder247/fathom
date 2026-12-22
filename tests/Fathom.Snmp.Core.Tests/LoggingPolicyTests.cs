// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Runtime.CompilerServices;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// Logging policy is a word at a level. Every node logs under its own path, so the configuration's `Logging`
/// block at any level reaches everything beneath it by category prefix (operational logging: the engine
/// about itself). Rules on the data live at the plane, where a sample is fully stamped, and fire once per
/// sample however many readers there are. A failed tick has an id.
/// </summary>
public class LoggingPolicyTests
{
    private sealed class Wire(SnmpTarget target, bool broken = false) : ISnmpQueryable
    {
        public async IAsyncEnumerable<SnmpVariableSample> GetAsync(
            IReadOnlyList<SnmpObjectReference> objects, [EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.Yield();
            if (broken) throw new SnmpUnreachableException($"'{target.Name}' is not answering");
            foreach (SnmpObjectReference o in objects)
                yield return new SnmpVariableSample(o, o.Name == "ifOperStatus.1" || o.Oid.ToString() == "1.3.6.1.2.1.2.2.1.8.1" ? SnmpValue.Integer(2) : SnmpValue.Integer(1), DateTimeOffset.UnixEpoch) { Target = target.Name };
        }

        public IAsyncEnumerable<SnmpVariableSample> WalkAsync(SnmpObjectReference root, CancellationToken ct = default) => GetAsync([root], ct);
    }

    private static IConfigurationSection Section(string json)
        => new ConfigurationBuilder().AddJsonStream(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json))).Build().GetSection("Fathom");

    private static (FakeLogCollector Log, ILoggerFactory Loggers) Logging()
    {
        var provider = new FakeLoggerProvider();
        return (provider.Collector, new LoggerFactory([provider]));
    }

    private static Task<bool> Until(Func<bool> condition) => Eventually.TrueAsync(condition);

    private const string Lab = """
    { "Fathom": {
        "Environments": { "lab": {
            "Logging": { "Providers": { "Console": "Warning" } },
            "Variables": [ { "Objects": [ "ifOperStatus.1" ], "Interval": "00:00:10" } ],
            "Scopes": { "dc-a": {
                "Logging": { "Level": "Debug" },
                "Targets": { "core-1": { "Address": "10.0.0.1", "Logging": { "Kinds": { "Wire": "Trace" } } } } } } } },
        "Watches": { "ports": { "Rules": [ { "When": "Object.Name == \"ifOperStatus.1\" && Value.ToInt64() == 2", "Level": "Warning", "Message": "port 1 is down" },
                              { "When": "Value.ToInt64() == 2", "Level": "Information", "Message": "a two" } ] } } } }
    """;

    [Fact]
    public async Task Every_node_logs_under_its_own_path()
    {
        (FakeLogCollector log, ILoggerFactory loggers) = Logging();
        await using FathomEnvironments lab = FathomEnvironments.Build(Section(Lab), channels: t => new Wire(t), loggers: loggers);

        await lab.GetAsync(["ifOperStatus.1"]).ToListAsync();

        Assert.Contains(log.GetSnapshot(), r => r.Category == "Fathom.Reads.lab.dc-a.core-1" && r.Id.Id == 1000);   // the read, at its path
    }

    /// <summary>
    /// A rule at the plane sees the sample as everything above the environment does: fully stamped. It fires
    /// once per sample however many readers the plane has, because the plane reads itself once for all rules.
    /// </summary>
    [Fact]
    public async Task A_rule_at_the_plane_fires_once_per_sample_with_full_provenance()
    {
        var clock = new FakeTimeProvider();
        (FakeLogCollector log, ILoggerFactory loggers) = Logging();
        await using FathomEnvironments lab = FathomEnvironments.Build(Section(Lab), channels: t => new Wire(t), clock: clock, loggers: loggers);
        await using var plane = new FathomDataPlane(lab, new FathomPollPlan(["ifOperStatus.1"], TimeSpan.FromSeconds(10)));
        using IDisposable rules = plane.Log(
            loggers.CreateLogger(FathomLogKind.Category(FathomLogKind.Rules, "lab")),
            FathomLogRule.Parse("Object.Name == \"ifOperStatus.1\" && Value.ToInt64() == 2", LogLevel.Warning, "port 1 is down"),
            new FathomLogRule(sample => sample.Value.As<int>() == 2, LogLevel.Information, "a two"));
        Task<SnmpVariableSample> another = plane.FirstAsync().AsTask();                        // a second reader beside the rules
        Assert.True(await Until(() => plane.Readers == 2), "the rules and the reader should attach");

        clock.Advance(TimeSpan.FromSeconds(10));
        await another;
        Assert.True(await Until(() => log.GetSnapshot().Count(r => r.Id.Id == 1010) == 2), "each rule should fire once");

        FakeLogRecord down = Assert.Single(log.GetSnapshot(), r => r.Id.Id == 1010 && r.Level == LogLevel.Warning);
        Assert.Equal("Fathom.Rules.lab", down.Category);
        Assert.Contains("port 1 is down", down.Message, StringComparison.Ordinal);
        Assert.Contains(down.StructuredState!, pair => pair.Key == "Environment" && pair.Value == "lab");
        Assert.Contains(down.StructuredState!, pair => pair.Key == "Scope" && pair.Value == "dc-a");
        Assert.Contains(down.StructuredState!, pair => pair.Key == "Target" && pair.Value == "core-1");
        Assert.Contains(down.StructuredState!, pair => pair.Key == "ObjectName" && pair.Value == "ifOperStatus.1");
    }

    [Fact]
    public void The_configurations_watch_rules_are_compiled_at_composition()
    {
        Assert.Equal(2, FathomEnvironmentComposition.Rules(FathomConfiguration.Bind(Section(Lab))).Count);
    }

    [Fact]
    public async Task A_failed_tick_is_logged_with_its_id_and_the_cadence_continues()
    {
        var clock = new FakeTimeProvider();
        (FakeLogCollector log, ILoggerFactory loggers) = Logging();
        await using FathomEnvironments lab = FathomEnvironments.Build(Section(Lab), channels: t => new Wire(t, broken: true), clock: clock, loggers: loggers);
        await using FathomMonitor polled = lab.Observe(new FathomPollPlan(["ifOperStatus.1"], TimeSpan.FromSeconds(10)));

        clock.Advance(TimeSpan.FromSeconds(10));
        Assert.True(await Until(() => log.GetSnapshot().Any(r => r.Id.Id == 1006)), "the failed tick should be logged");
        clock.Advance(TimeSpan.FromSeconds(10));
        Assert.True(await Until(() => log.GetSnapshot().Any(r => r.Id.Id == 1040)), "the next tick should be tried and said at Debug");
        Assert.Single(log.GetSnapshot(), r => r.Id.Id == 1006);                                    // said once a streak (beta PERF-004)

        FakeLogRecord failed = log.GetSnapshot().First(r => r.Id.Id == 1006);
        Assert.Equal(LogLevel.Warning, failed.Level);
        Assert.IsType<SnmpUnreachableException>(failed.Exception);
        Assert.Equal("Fathom.Polls.lab.dc-a.core-1", failed.Category);
    }

    private sealed class Switched(SnmpTarget target, StrongBox<bool> broken) : ISnmpQueryable
    {
        public IAsyncEnumerable<SnmpVariableSample> GetAsync(IReadOnlyList<SnmpObjectReference> objects, CancellationToken ct = default)
            => new Wire(target, broken.Value).GetAsync(objects, ct);

        public IAsyncEnumerable<SnmpVariableSample> WalkAsync(SnmpObjectReference root, CancellationToken ct = default) => GetAsync([root], ct);
    }

    /// <summary>
    /// A node that keeps failing says so once at Warning, then at Debug, and once at Information when it answers again
    /// (beta PERF-004): an outage costs a line per state change, not a line per tick.
    /// </summary>
    [Fact]
    public async Task A_failing_node_says_the_failure_once_and_the_recovery_once()
    {
        var clock = new FakeTimeProvider();
        var broken = new StrongBox<bool>(true);
        (FakeLogCollector log, ILoggerFactory loggers) = Logging();
        await using FathomEnvironments lab = FathomEnvironments.Build(Section(Lab), channels: t => new Switched(t, broken), clock: clock, loggers: loggers);
        await using FathomMonitor polled = lab.Observe(new FathomPollPlan(["ifOperStatus.1"], TimeSpan.FromSeconds(10)));

        for (int tick = 1; tick <= 3; tick++)
        {
            clock.Advance(TimeSpan.FromSeconds(10));
            int seen = tick;
            Assert.True(await Until(() => log.GetSnapshot().Count(r => r.Id.Id is 1006 or 1040) == seen));
        }

        broken.Value = false;
        clock.Advance(TimeSpan.FromSeconds(10));
        Assert.True(await Until(() => log.GetSnapshot().Any(r => r.Id.Id == 1041)));

        Assert.Single(log.GetSnapshot(), r => r.Id.Id == 1006);
        Assert.Equal(2, log.GetSnapshot().Count(r => r.Id.Id == 1040 && r.Level == LogLevel.Debug));
        FakeLogRecord recovered = Assert.Single(log.GetSnapshot(), r => r.Id.Id == 1041);
        Assert.Equal(LogLevel.Information, recovered.Level);
        Assert.Contains("after 3 failed tick(s)", recovered.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_configurations_logging_blocks_become_filter_rules_on_the_nodes_categories()
    {
        using ServiceProvider services = new ServiceCollection().AddFathom(Section(Lab)).BuildServiceProvider();

        IList<LoggerFilterRule> rules = services.GetRequiredService<IOptions<LoggerFilterOptions>>().Value.Rules;

        Assert.Contains(rules, r => r.ProviderName is null && r.CategoryName == "Fathom.Reads.lab.dc-a" && r.LogLevel == LogLevel.Debug);
        Assert.Contains(rules, r => r.ProviderName is null && r.CategoryName == "Fathom.Wire.lab.dc-a" && r.LogLevel == LogLevel.Debug);
        Assert.Contains(rules, r => r.CategoryName == "Fathom.Wire.lab.dc-a.core-1" && r.LogLevel == LogLevel.Trace);   // the nearer word, on the longer prefix
        Assert.Contains(rules, r => r.ProviderName == "Console" && r.CategoryName == "Fathom.Polls.lab" && r.LogLevel == LogLevel.Warning);   // "to there"
        Assert.DoesNotContain(rules, r => r.ProviderName is null && r.CategoryName == "Fathom.Reads.lab");                 // the environment set no level of its own
    }

    [Fact]
    public void A_rule_that_is_not_a_predicate_stops_the_deployment_with_the_path_to_it()
    {
        const string Broken = """{ "Fathom": { "Environments": { "lab": { "Targets": { "10.0.0.1": { } } } }, "Watches": { "up": { "Rules": [ { "When": "Value.ToInt64() >", "Message": "x" } ] } } } }""";

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => FathomConfiguration.Bind(Section(Broken)));
        Assert.Contains("Fathom:Watches:up:Rules:0:When", refused.Message, StringComparison.Ordinal);
        Assert.Contains("not a predicate", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_wire_logs_the_pdu_and_at_trace_every_varbind_in_rfc_words()
    {
        SnmpVariableSet captured = SnmpVariableSet.From(
        [
            new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1"u8.ToArray())),
            new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.10.1"), SnmpValue.Counter32(500)),
        ]);
        await using ISnmpListener served = captured.Serve();
        await using var exchange = new UdpSnmpExchange();
        var log = new FakeLogger();
        await using var channel = new SnmpChannel(
            new SnmpTarget { Name = "sim", EndPoint = served.EndPoint, Timeout = TimeSpan.FromSeconds(10) }, exchange, new BerSnmpCodec(), logger: log);

        await channel.GetVariablesAsync([SnmpMib.Default.Reference("sysName.0"), SnmpMib.Default.Reference("ifInOctets.1")]);

        IReadOnlyList<FakeLogRecord> records = log.Collector.GetSnapshot();
        Assert.Contains(records, r => r.Id.Id == 1100 && r.Message.Contains("GetRequest", StringComparison.Ordinal));
        Assert.Contains(records, r => r.Id.Id == 1101);
        Assert.Equal(2, records.Count(r => r.Id.Id == 1108 && r.Level == LogLevel.Trace));
    }
}
