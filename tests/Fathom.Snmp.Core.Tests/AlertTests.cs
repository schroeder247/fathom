// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Text.Json;
using Fathom.Mibs;
using Fathom.Snmp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>An alert is a change.</b> A rule says so once when it becomes true of a port, or of a device, and once when it is over;
/// a <c>file</c> and a <c>webhook</c> sink take the samples and the alerts out of the process.
/// </summary>
public sealed class AlertTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 23, 9, 0, 0, TimeSpan.Zero);
    private readonly string _folder = Directory.CreateTempSubdirectory("fathom-alerts-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static SnmpVariableSample Port(int minute, int status, uint port = 1, string target = "sw-1")
        => new SnmpVariableSample(IfMib.IfOperStatus.Oid.Append(port), SnmpValue.Integer(status), T0.AddMinutes(minute)) { Environment = "campus", Target = target }.Deserialized(SnmpMib.Default);

    private static SnmpVariableSample Dark(int minute, SnmpObjectReference asked, Exception? failure = null)
        => SnmpVariableSample.FromFailure(asked, failure ?? new SnmpUnreachableException("'10.0.0.1:161' did not answer"), T0.AddMinutes(minute)) with { Environment = "campus", Target = "sw-1" };

    private static FathomLogRule Rule(string when, int held = 0, TimeSpan? repeat = null)
        => FathomLogRule.Parse(when, LogLevel.Warning, "port is down") with { For = TimeSpan.FromMinutes(held), Repeat = repeat };

    // Each alert as its state and the minute it was said.
    private static async Task<string[]> Said(FathomLogRule rule, params SnmpVariableSample[] samples)
        => await samples.ToAsyncEnumerable().Alerts(rule).Select(alert => $"{alert.State} {(alert.Sample.At - T0).TotalMinutes} {alert.Subject}").ToArrayAsync(TestContext.Current.CancellationToken);

    [Fact]
    public async Task A_port_that_stays_down_is_one_alert_and_one_clear()
        => Assert.Equal(["Raised 1 campus/sw-1 ifOperStatus.1", "Raised 2 campus/sw-1 ifOperStatus.2", "Cleared 4 campus/sw-1 ifOperStatus.1", "Raised 5 campus/sw-1 ifOperStatus.1"],
            await Said(Rule("Value == \"down\""), Port(0, 1), Port(1, 2), Port(2, 2), Port(2, 2, port: 2), Port(3, 2), Port(4, 1), Port(5, 2)));

    [Fact]
    public async Task A_rule_with_For_waits_and_a_port_that_bounces_is_never_said()
    {
        Assert.Equal(["Raised 5 campus/sw-1 ifOperStatus.1", "Cleared 7 campus/sw-1 ifOperStatus.1"],
            await Said(Rule("Value == 2", held: 5), Port(0, 2), Port(3, 2), Port(5, 2), Port(6, 2), Port(7, 1)));
        Assert.Empty(await Said(Rule("Value == 2", held: 5), Port(0, 2), Port(3, 2), Port(4, 1), Port(5, 2), Port(9, 2)));
    }

    [Fact]
    public async Task A_rule_with_Repeat_says_it_again_while_it_lasts()
        => Assert.Equal(["Raised 0 campus/sw-1 ifOperStatus.1", "Repeated 60 campus/sw-1 ifOperStatus.1", "Repeated 125 campus/sw-1 ifOperStatus.1"],
            await Said(Rule("Value == 2", repeat: TimeSpan.FromHours(1)), Port(0, 2), Port(30, 2), Port(60, 2), Port(119, 2), Port(125, 2)));

    /// <summary>A device that stops answering is one alert however many tables it is asked for, and any answer from it is the end of it.</summary>
    [Fact]
    public async Task A_device_that_goes_dark_is_one_alert()
        => Assert.Equal(["Raised 1 campus/sw-1", "Cleared 3 campus/sw-1"],
            await Said(Rule("IsUnreachable"), Port(0, 1), Dark(1, IfMib.IfTable), Dark(1, SnmpV2Mib.SysUpTime), Dark(2, IfMib.IfTable), Port(3, 1), Port(3, 1, port: 2)));

    /// <summary>A refusal is an answer: the device is there.</summary>
    [Fact]
    public async Task A_device_that_answers_with_an_error_is_reachable()
        => Assert.Empty(await Said(Rule("IsUnreachable"), Dark(1, IfMib.IfTable, new SnmpNoSuchObjectException("no such object"))));

    /// <summary>What a dark device's ports are is not known, so the alert on one is neither ended nor raised again.</summary>
    [Fact]
    public async Task An_alert_on_a_port_outlives_a_poll_that_failed()
        => Assert.Equal(["Raised 1 campus/sw-1 ifOperStatus.1", "Cleared 4 campus/sw-1 ifOperStatus.1"],
            await Said(Rule("Value == 2"), Port(1, 2), Dark(2, IfMib.IfOperStatus.Oid.Append(1)), Port(3, 2), Port(4, 1)));

    [Fact]
    public async Task An_alert_reads_as_one_line()
    {
        FathomAlert[] alerts = await new[] { Port(0, 2), Port(12, 1) }.ToAsyncEnumerable().Alerts(Rule("Value == 2")).ToArrayAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["port is down: campus/sw-1 ifOperStatus.1 = down", "cleared after 12m 0s: port is down: campus/sw-1 ifOperStatus.1 = up"], alerts.Select(alert => alert.ToString()));
    }

    /// <summary>What a counter has counted since the device started says nothing; how fast it goes does.</summary>
    [Fact]
    public void An_alert_on_a_counter_says_how_fast()
    {
        SnmpVariableSample busy = new SnmpVariableSample(IfMib.IfInOctets.Oid.Append(1), SnmpValue.Counter32(4_000_000_000), T0) { Environment = "campus", Target = "sw-1", Rate = 98_848_874.5 }.Deserialized(SnmpMib.Default);

        Assert.StartsWith("port is down: campus/sw-1 ifInOctets.1 = 98848874.5", new FathomAlert(Rule("Rate > 1"), FathomAlertState.Raised, busy, T0).ToString(), StringComparison.Ordinal);
    }

    // ── a counter's rate ──────────────────────────────────────────────────────────────────────────

    /// <summary>A polled counter says how fast it goes, so a rule and a watch may ask; one that went down says nothing.</summary>
    [Fact]
    public async Task A_polled_counter_carries_its_rate()
    {
        var clock = new FakeTimeProvider(T0);
        var counted = new Queue<uint>([1_000, 11_000, 500, 1_500]);
        var device = new Counting(clock, counted);
        await using FathomMonitor monitor = new SnmpVariableScope(IfMib.IfInOctets.Oid, device, clock: clock).Watch(new FathomPollPlan([IfMib.IfInOctets.Oid.Append(1)], TimeSpan.FromSeconds(10)));
        await using IAsyncEnumerator<SnmpVariableSample> reading = monitor.GetAsyncEnumerator(TestContext.Current.CancellationToken);
        List<double?> rates = [];
        for (int i = 0; i < 4; i++)
        {
            ValueTask<bool> next = reading.MoveNextAsync();
            clock.Advance(TimeSpan.FromSeconds(10));
            Assert.True(await next);
            rates.Add(reading.Current.Rate);
        }

        Assert.Equal([null, 1_000, null, 100], rates);
        Assert.True(FathomPredicates.Compile("Rate * 8 > 5000")(Rated(1_000)));
        Assert.False(FathomPredicates.Compile("Rate * 8 > 5000")(Rated(null)));

        static SnmpVariableSample Rated(double? rate) => new(IfMib.IfInOctets.Oid.Append(1), SnmpValue.Counter32(1), T0) { Rate = rate };
    }

    private sealed class Counting(TimeProvider clock, Queue<uint> counted) : ISnmpQueryable
    {
        public IAsyncEnumerable<SnmpVariableSample> GetAsync(IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken = default)
            => objects.Select(one => new SnmpVariableSample(one, SnmpValue.Counter32(counted.Dequeue()), clock.GetUtcNow())).ToAsyncEnumerable();

        public IAsyncEnumerable<SnmpVariableSample> WalkAsync(SnmpObjectReference root, CancellationToken cancellationToken = default) => GetAsync([root], cancellationToken);
    }

    // ── the rest of the row ───────────────────────────────────────────────────────────────────────

    // Two ports: 1 went down by itself, 2 was shut. The names come after the states, as a device sends its columns.
    private static ISnmpListener Ports() => SnmpVariableSet.From([
        new Varbind(IfMib.IfOperStatus.Oid.Append(1), SnmpValue.Integer(2)), new Varbind(IfMib.IfOperStatus.Oid.Append(2), SnmpValue.Integer(2)),
        new Varbind(IfMib.IfAdminStatus.Oid.Append(1), SnmpValue.Integer(1)), new Varbind(IfMib.IfAdminStatus.Oid.Append(2), SnmpValue.Integer(2)),
        new Varbind(IfMib.IfName.Oid.Append(1), SnmpValue.OctetString("Gi1/0/1"u8.ToArray())), new Varbind(IfMib.IfName.Oid.Append(2), SnmpValue.OctetString("Gi1/0/2"u8.ToArray())),
        new Varbind(IfMib.IfAlias.Oid.Append(1), SnmpValue.OctetString("uplink to core"u8.ToArray()))]).Serve(writeCommunity: "private");

    /// <summary>A rule asks what the rest of the row says, whatever order it is polled in: a port somebody shut is no alert, and one that failed is named as its operator knows it.</summary>
    [Fact]
    public async Task A_port_that_was_shut_is_no_alert_and_one_that_failed_is_named()
    {
        using var receiver = new Receiver();
        var clock = new FakeTimeProvider(T0);
        await using ISnmpListener device = Ports();
        FathomConfig config = new FathomConfig()
            .Environment("lab", lab => lab.Target("sw-1", device.EndPoint.ToString()).Variable("ifOperStatus", v => v.WithObjects("ifAdminStatus", "ifName", "ifAlias").WithInterval(TimeSpan.FromSeconds(10))))
            .Watch("ports", w => w.WithSinks("ops").Rule("Object.Name.StartsWith(\"ifOperStatus\") && Value == \"down\" && Column(\"ifAdminStatus\") != \"Down\"", LogLevel.Warning, "port is down"))
            .Sink("ops", s => s.WithKind("webhook").WithSetting("Url", receiver.Url));
        await using FathomHost fathom = FathomHost.From(config, services => services.AddSingleton<TimeProvider>(clock).AddFakeLogging());
        await fathom.StartAsync(TestContext.Current.CancellationToken);
        await Polled(fathom, clock, 2, readers: 2);
        await fathom.StopAsync(TestContext.Current.CancellationToken);

        JsonElement said = JsonElement.Parse(Assert.Single(receiver.Posts).Body);
        Assert.Equal("port is down: lab/sw-1 Gi1/0/1 (uplink to core) ifOperStatus.1 = down", said.GetProperty("text").GetString());
        Assert.Equal("Gi1/0/1 (uplink to core)", said.GetProperty("interface").GetString());
        FakeLogRecord logged = Assert.Single(fathom.Services.GetRequiredService<FakeLogCollector>().GetSnapshot(), record => record.Id.Id == 1010);
        Assert.StartsWith("port is down: lab/sw-1 Gi1/0/1 (uplink to core) ifOperStatus.1 = 2", logged.Message, StringComparison.Ordinal);
        Assert.Equal("Gi1/0/1 (uplink to core)", logged.GetStructuredStateValue("Interface"));
    }

    /// <summary>A sample that no poll read, or whose variable does not poll the column, has nothing beside it; a rule that asks is still about the object.</summary>
    [Fact]
    public void A_column_nobody_polled_is_null_and_does_not_hide_a_port()
    {
        Assert.Null(Port(0, 2).Column("ifAdminStatus"));
        Assert.True(FathomPredicates.Compile("Value == \"down\" && Column(\"ifAdminStatus\") != \"down\"")(Port(0, 2)));
        Assert.False(Rule("Column(\"ifAdminStatus\") == \"down\"").PerDevice);
    }

    // ── in a config ───────────────────────────────────────────────────────────────────────────────

    private static FathomConfig Watching(string address, Action<FathomWatchOptions> watch) => new FathomConfig()
        .Environment("lab", lab => lab.Target("sw-1", address).Variable("ifOperStatus", v => v.WithInterval(TimeSpan.FromSeconds(10))))
        .Watch("ports", watch);

    private static ISnmpListener Down() => SnmpVariableSet.From([new Varbind(IfMib.IfOperStatus.Oid.Append(1), SnmpValue.Integer(2))]).Serve(writeCommunity: "private");

    /// <summary>The log says a port is down once over many polls, and a config changed beside the rule does not say it again.</summary>
    [Fact]
    public async Task The_log_says_it_once_and_a_reload_does_not_say_it_again()
    {
        var clock = new FakeTimeProvider(T0);
        await using ISnmpListener device = Down();
        FathomConfig config = Watching(device.EndPoint.ToString(), w => w.Rule("Value == \"down\"", LogLevel.Warning, "port is down"));
        await using FathomHost fathom = FathomHost.From(config, services => services.AddSingleton<TimeProvider>(clock).AddFakeLogging());
        FakeLogCollector log = fathom.Services.GetRequiredService<FakeLogCollector>();
        await fathom.StartAsync(TestContext.Current.CancellationToken);
        await Polled(fathom, clock, 3);
        Assert.True(await Eventually.TrueAsync(() => log.GetSnapshot().Any(record => record.Id.Id == 1010)));

        fathom.Set("Watches:other:Where", "Value == 7");
        await Polled(fathom, clock, 3);

        Assert.Single(log.GetSnapshot(), record => record.Id.Id == 1010);
    }

    /// <summary>A rule in a file says its times as every other key does, and a Repeat of nothing is every poll.</summary>
    [Fact]
    public void A_rule_in_a_file_says_how_long_and_how_often()
    {
        string path = Path.Combine(_folder, "fathom.yaml");
        File.WriteAllText(path, """
            Fathom:
              Watches:
                ports: { Rules: [ { When: 'Value == 2', Level: Warning, Message: down, For: 2m, Repeat: 0s } ] }
            """);

        FathomLogRuleOptions rule = FathomConfig.Bind(FathomConfigFile.Read(path, reloadOnChange: false).GetSection("Fathom")).Watches["ports"].Rules[0];

        Assert.Equal((TimeSpan.FromMinutes(2), TimeSpan.Zero), (rule.For, rule.Repeat));
    }

    // Everything that reads the plane is reading before the first tick: a sink attaches as it starts, beside the rules.
    private static async Task Polled(FathomHost fathom, FakeTimeProvider clock, int times, int readers = 1)
    {
        Assert.True(await Eventually.TrueAsync(() => fathom.Plane?.Readers >= readers));
        for (int i = 0; i < times; i++)
        {
            long ticks = fathom.Plane!.Status.Ticks;
            clock.Advance(TimeSpan.FromSeconds(10));
            Assert.True(await Eventually.TrueAsync(() => fathom.Plane!.Status.Ticks > ticks));
        }
    }

    // ── file ──────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_file_sink_writes_a_line_of_json_a_sample_in_a_file_a_day()
    {
        var sink = new FathomFileSink("history", new FathomSinkOptions().WithKind("file").WithSetting("Path", Path.Combine(_folder, "deep", "history-{date}.jsonl")));

        await sink.RunAsync(new[] { Port(0, 2), Dark(1, IfMib.IfTable), Port(24 * 60, 1) }.ToAsyncEnumerable(), TestContext.Current.CancellationToken);
        await sink.RunAsync(new[] { Port(24 * 60 + 1, 1) }.ToAsyncEnumerable(), TestContext.Current.CancellationToken);

        string[] first = File.ReadAllLines(Path.Combine(_folder, "deep", "history-2026-12-23.jsonl"));
        Assert.Equal(2, File.ReadAllLines(Path.Combine(_folder, "deep", "history-2026-12-24.jsonl")).Length);     // appended to, not begun again
        Assert.Equal("""{"at":"2026-12-23T09:00:00+00:00","environment":"campus","target":"sw-1","object":"ifOperStatus.1","value":2,"text":"down"}""", first[0]);
        Assert.Equal("'10.0.0.1:161' did not answer", JsonElement.Parse(first[1]).GetProperty("error").GetString());
    }

    // ── webhook ───────────────────────────────────────────────────────────────────────────────────

    // A receiver on loopback: it answers each post with the next status, and keeps what it was sent.
    private sealed class Receiver : IDisposable
    {
        private readonly HttpListener _http = new();
        private readonly Queue<int> _statuses;

        public Receiver(params int[] statuses)
        {
            _statuses = new Queue<int>(statuses);
            Url = $"http://127.0.0.1:{FreePort.Next()}/hook/s3cret/";
            _http.Prefixes.Add(Url);
            _http.Start();
            _ = AnswerAsync();
        }

        public string Url { get; }

        public System.Collections.Concurrent.ConcurrentQueue<(string Body, string? Authorization)> Posts { get; } = new();

        private async Task AnswerAsync()
        {
            try
            {
                while (true)
                {
                    HttpListenerContext post = await _http.GetContextAsync();
                    using var body = new StreamReader(post.Request.InputStream);
                    Posts.Enqueue((await body.ReadToEndAsync(), post.Request.Headers["Authorization"]));
                    post.Response.StatusCode = _statuses.TryDequeue(out int status) ? status : 200;
                    post.Response.Close();
                }
            }
            catch (Exception stopped) when (stopped is HttpListenerException or ObjectDisposedException) { /* disposed */ }
        }

        public void Dispose() => _http.Close();
    }

    private static FathomSinkOptions Webhook(string url) => new FathomSinkOptions().WithKind("webhook").WithSetting("Url", url);

    private static IAsyncEnumerable<FathomAlert> DownThenUp() => new[] { Port(0, 2), Port(12, 1) }.ToAsyncEnumerable().Alerts(Rule("Value == 2"));

    [Fact]
    public async Task A_webhook_sink_posts_each_alert_in_order()
    {
        using var receiver = new Receiver();

        await new FathomWebhookSink("ops", Webhook(receiver.Url).WithSetting("Authorization", "Bearer abc")).RunAsync(DownThenUp(), TestContext.Current.CancellationToken);

        (string Body, string? Authorization)[] posts = [.. receiver.Posts];
        Assert.Equal(2, posts.Length);
        Assert.Equal("Bearer abc", posts[0].Authorization);
        JsonElement raised = JsonElement.Parse(posts[0].Body), cleared = JsonElement.Parse(posts[1].Body);
        Assert.Equal(("port is down: campus/sw-1 ifOperStatus.1 = down", "raised", "warning", "sw-1", "down"),
            (raised.GetProperty("text").GetString(), raised.GetProperty("state").GetString(), raised.GetProperty("level").GetString(), raised.GetProperty("target").GetString(), raised.GetProperty("value").GetString()));
        Assert.Equal(("cleared", "2026-12-23T09:00:00.0000000+00:00"), (cleared.GetProperty("state").GetString(), cleared.GetProperty("since").GetString()));
    }

    /// <summary>A body of your own, for a receiver that reads another word than text; what a device says stays inside its string.</summary>
    [Fact]
    public async Task A_webhook_body_of_your_own_is_filled_as_json()
    {
        using var receiver = new Receiver();
        FathomLogRule rule = FathomLogRule.Parse("Value == 2", LogLevel.Warning, "\"},\"x\":{\"");

        await new FathomWebhookSink("ops", Webhook(receiver.Url).WithSetting("Body", """{"content":"[{state}] {message}","embeds":[{"title":"{target}"}]}"""))
            .RunAsync(new[] { Port(0, 2) }.ToAsyncEnumerable().Alerts(rule), TestContext.Current.CancellationToken);

        JsonElement body = JsonElement.Parse(Assert.Single(receiver.Posts).Body);
        Assert.Equal("[raised] \"},\"x\":{\"", body.GetProperty("content").GetString());
        Assert.Equal("sw-1", body.GetProperty("embeds")[0].GetProperty("title").GetString());
    }

    /// <summary>A receiver that is busy is asked again; one that refuses is not, and the next alert is still sent. The log never says the address.</summary>
    [Fact]
    public async Task A_delivery_is_tried_again_when_waiting_may_mend_it_and_said_when_it_is_given_up()
    {
        using var receiver = new Receiver(503, 200, 404);
        var clock = new FakeTimeProvider(T0);
        var log = new FakeLogCollector();
        using ILoggerFactory told = new LoggerFactory([new FakeLoggerProvider(log)]);

        Task sending = new FathomWebhookSink("ops", Webhook(receiver.Url), told, clock).RunAsync(DownThenUp(), TestContext.Current.CancellationToken);
        Assert.True(await Eventually.TrueAsync(() =>
        {
            clock.Advance(TimeSpan.FromSeconds(5));
            return sending.IsCompleted;
        }));
        await sending;

        Assert.Equal(3, receiver.Posts.Count);                                                // busy, then taken; then refused once
        FakeLogRecord lost = Assert.Single(log.GetSnapshot(), record => record.Id.Id == 1056);
        Assert.Contains("cleared after 12m 0s", lost.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("s3cret", lost.Message + lost.Exception, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("webhook", "Url", "ftp://x/", "Settings:Url is not an address")]
    [InlineData("webhook", "Level", "x", "Settings:Url is missing")]
    [InlineData("webhook", "Body", "{", "Settings:Url is missing")]
    [InlineData("file", "Level", "x", "Settings:Path is missing")]
    public async Task A_sink_that_lacks_what_it_needs_is_refused_at_start_by_its_key(string kind, string setting, string value, string expected)
    {
        await using FathomHost fathom = FathomHost.From(Watching("192.0.2.1", w => w.WithSinks("out").Rule("Value == 2", LogLevel.Warning, "down")).Sink("out", s => s.WithKind(kind).WithSetting(setting, value)));

        InvalidOperationException refused = await Assert.ThrowsAsync<InvalidOperationException>(() => fathom.StartAsync(TestContext.Current.CancellationToken));

        Assert.Contains($"Fathom:Sinks:out:{expected}", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_webhook_no_rule_feeds_is_refused_at_start()
    {
        await using FathomHost fathom = FathomHost.From(Watching("192.0.2.1", w => w.WithSinks("out")).Sink("out", s => s.WithKind("webhook").WithSetting("Url", "https://192.0.2.9/")));

        InvalidOperationException refused = await Assert.ThrowsAsync<InvalidOperationException>(() => fathom.StartAsync(TestContext.Current.CancellationToken));

        Assert.Contains("takes alerts, and no watch that feeds it (ports) has Rules", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>The whole of it from a config: a device's port is down over several polls, and the receiver hears once.</summary>
    [Fact]
    public async Task A_config_sends_one_alert_a_change_to_a_webhook()
    {
        using var receiver = new Receiver();
        var clock = new FakeTimeProvider(T0);
        await using ISnmpListener device = Down();
        await using FathomHost fathom = FathomHost.From(
            Watching(device.EndPoint.ToString(), w => w.WithSinks("ops").Rule("Value == \"down\"", LogLevel.Warning, "port is down")).Sink("ops", s => s.WithKind("webhook").WithSetting("Url", receiver.Url)),
            services => services.AddSingleton<TimeProvider>(clock));
        await fathom.StartAsync(TestContext.Current.CancellationToken);

        await Polled(fathom, clock, 3, readers: 2);                                          // the rules and the webhook
        await fathom.StopAsync(TestContext.Current.CancellationToken);

        Assert.Contains("port is down: lab/sw-1 ifOperStatus.1 = down", Assert.Single(receiver.Posts).Body, StringComparison.Ordinal);
    }
}
