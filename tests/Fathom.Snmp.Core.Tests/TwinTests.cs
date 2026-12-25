// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Runtime.CompilerServices;
using Fathom.Snmp;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// The twin: a sink whose state is the latest sample per object, answering as a device would. Fed by the
/// plane and served it is the proxy; fed from history it is a simulator; placed as a target's channel it is
/// the network replayed inside the tree. One type, three feeds.
/// </summary>
public class TwinTests
{
    private static readonly SnmpMib Mib = SnmpMib.Default;
    private static readonly SnmpTarget Core1 = new() { Name = "core-1", EndPoint = SnmpAddress.Parse("10.0.0.1") };
    private static readonly DateTimeOffset T0 = new(2026, 9, 7, 12, 0, 0, TimeSpan.Zero);

    private static SnmpVariableSample Sample(string oid, SnmpValue value, string target = "core-1", double seconds = 0)
        => new(Oid.Parse(oid), value, T0.AddSeconds(seconds)) { Target = target, Scope = "dc-a" };

    private static SnmpValue Text(string text) => SnmpValue.OctetString(System.Text.Encoding.UTF8.GetBytes(text));

    private static Task<bool> Until(Func<bool> condition) => Eventually.TrueAsync(condition);

    private sealed class Device : ISnmpQueryable
    {
        private int _polls;
        private uint _octets = 500;

        public int Polls => Volatile.Read(ref _polls);

        public async IAsyncEnumerable<SnmpVariableSample> GetAsync(
            IReadOnlyList<SnmpObjectReference> objects, [EnumeratorCancellation] CancellationToken ct = default)
        {
            Interlocked.Increment(ref _polls);
            _octets += 100;
            await Task.Yield();
            yield return new SnmpVariableSample(Oid.Parse("1.3.6.1.2.1.2.2.1.10.1"), SnmpValue.Counter32(_octets), DateTimeOffset.UnixEpoch);
            yield return new SnmpVariableSample(Oid.Parse("1.3.6.1.2.1.1.5.0"), Text("core-1"), DateTimeOffset.UnixEpoch);
        }

        public IAsyncEnumerable<SnmpVariableSample> WalkAsync(SnmpObjectReference root, CancellationToken ct = default) => GetAsync([root], ct);
    }

    private static SnmpRequestContext Anyone => new() { SecurityModel = 2, SecurityName = "public", PrincipalVetted = true };

    private static SnmpMessage Get(string oid) => new()
    {
        Version = SnmpVersion.V2c,
        Community = "public",
        Pdu = new Pdu { Type = PduType.GetRequest, RequestId = 1, Varbinds = [new Varbind(Oid.Parse(oid), SnmpValue.Null)] },
    };

    [Fact]
    public async Task A_twin_keeps_the_latest_sample_per_object_and_answers_as_a_device_would()
    {
        await using var twin = new SnmpTwin(Core1, Mib);

        await twin.WriteAsync(Sample("1.3.6.1.2.1.1.5.0", Text("before")));
        await twin.WriteAsync(Sample("1.3.6.1.2.1.1.5.0", Text("after"), seconds: 5));

        List<SnmpVariableSample> answered = await twin.GetAsync(["sysName.0", "sysDescr.0"]).ToListAsync();

        Assert.Single(twin);
        Assert.Equal("after", answered[0].Value.As<string>());
        Assert.Equal("sysName.0", answered[0].Object.Name);                         // deserialized on the way in
        Assert.True(answered[1].Value.IsException);                                  // noSuchObject, as a device says it
    }

    [Fact]
    public async Task A_twin_walks_its_state_in_oid_order_and_a_set_changes_what_it_answers()
    {
        await using var twin = new SnmpTwin(Core1, Mib);
        await twin.WriteAsync(Sample("1.3.6.1.2.1.2.2.1.10.2", SnmpValue.Counter32(2)));
        await twin.WriteAsync(Sample("1.3.6.1.2.1.1.5.0", Text("core-1")));
        await twin.WriteAsync(Sample("1.3.6.1.2.1.2.2.1.10.1", SnmpValue.Counter32(1)));

        Assert.Equal(["sysName.0", "ifInOctets.1", "ifInOctets.2"], (await twin.WalkAsync("1.3.6.1.2.1").ToListAsync()).Select(s => s.Object.Name));
        Assert.Equal(2, await twin.WalkAsync("ifTable").CountAsync());

        await twin.SetAsync([new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), Text("renamed"))]).ToListAsync();
        Assert.Equal("renamed", (await twin.GetAsync(["sysName.0"]).FirstAsync()).Value.As<string>());
    }

    /// <summary>
    /// The closure: a twin is a channel, so it stands where a device stands. The whole tree — provenance,
    /// cadence, the plane above — runs over what the twin was fed, with no socket anywhere.
    /// </summary>
    [Fact]
    public async Task A_twin_is_a_targets_channel_inside_an_environment()
    {
        var clock = new FakeTimeProvider();
        var twin = new SnmpTwin(Core1, Mib);
        await twin.WriteAsync(Sample("1.3.6.1.2.1.1.5.0", Text("core-1")));
        await twin.WriteAsync(Sample("1.3.6.1.2.1.2.2.1.10.1", SnmpValue.Counter32(4242)));
        await using var lab = new FathomEnvironment([FathomScope.Of("dc-a", [new FathomTargetNode(Core1, twin, clock: clock)])], name: "lab");

        SnmpVariableSample read = await lab.GetAsync(["ifInOctets.1"]).FirstAsync();
        Assert.Equal(("lab", "dc-a", "core-1", 4242u), (read.Environment, read.Scope, read.Target, read.Value.As<uint>()));

        await using FathomMonitor polled = lab.Watch(new FathomPollPlan(["sysName.0"], TimeSpan.FromSeconds(10)));
        Task<SnmpVariableSample> first = polled.FirstAsync().AsTask();
        Assert.True(await Until(() => polled.Readers == 1), "the reader should attach");
        clock.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal("core-1", (await first).Value.As<string>());
    }

    /// <summary>Fed by the plane and asked twenty times, the twin is the proxy: the device saw one poll.</summary>
    [Fact]
    public async Task A_twin_fed_by_the_plane_is_the_proxy_and_readers_do_not_reach_the_device()
    {
        var clock = new FakeTimeProvider();
        var device = new Device();
        await using var branch = new SnmpVariableScope("1.3.6.1.2.1", device, null, clock, Mib);
        await using var plane = new FathomDataPlane(branch, new FathomPollPlan([Mib.Reference("1.3.6.1.2.1")], TimeSpan.FromSeconds(30)));
        await using var twin = new SnmpTwin(Core1, Mib);
        using var stop = new CancellationTokenSource();
        Task feeding = twin.WriteAsync(plane, stop.Token);

        Assert.True(await Until(() => plane.Readers == 1), "the twin's feed should attach");
        clock.Advance(TimeSpan.FromSeconds(30));
        Assert.True(await Until(() => twin.Count == 2), "the twin should have the tick");

        var agent = new SnmpAgent(twin, "public");
        for (int i = 0; i < 20; i++)
        {
            SnmpMessage? reply = await agent.HandleAsync(Get("1.3.6.1.2.1.2.2.1.10.1"), Anyone);
            Assert.Equal(600u, reply!.Pdu.Varbinds[0].Value.As<uint>());
        }

        Assert.Equal(1, device.Polls);
        await stop.CancelAsync();
        try { await feeding; } catch (OperationCanceledException) { /* stopped */ }
    }

    /// <summary>A stream served is one twin per target, each on its own socket, read back over real UDP.</summary>
    [Fact]
    public async Task A_stream_served_binds_one_endpoint_per_target_and_answers_over_udp()
    {
        SnmpVariableSample[] history =
        [
            Sample("1.3.6.1.2.1.1.5.0", Text("core-1")),
            Sample("1.3.6.1.2.1.1.5.0", Text("core-2"), target: "core-2"),
            Sample("1.3.6.1.2.1.2.2.1.10.1", SnmpValue.Counter32(77), target: "core-2", seconds: 1),
        ];
        await using SnmpServedTwins served = history.ToAsyncEnumerable().Serve();
        await Task.WhenAll(served.WhenServedAsync("core-1"), served.WhenServedAsync("core-2")).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.True(await Until(() => served["core-2"].Count == 2), "core-2 is served from its first sample, and its counter is its second");

        await using var exchange = new UdpSnmpExchange();
        await using var channel = new SnmpChannel(
            new SnmpTarget { Name = "via-twin", EndPoint = served.EndPoints["core-2"], Timeout = TimeSpan.FromSeconds(10) }, exchange, new BerSnmpCodec());
        SnmpVariableSet read = await channel.GetVariablesAsync([Mib.Reference("sysName.0"), Mib.Reference("ifInOctets.1")], Mib);

        Assert.Equal("core-2", read.Get<string>("sysName.0"));
        Assert.Equal(77u, read.Get<uint>("ifInOctets.1"));
        Assert.Equal("core-1", served["core-1"].Target.Name);
        Assert.Equal(new IPEndPoint(IPAddress.Loopback, served.EndPoints["core-1"].Port), served.EndPoints["core-1"]);
    }

    /// <summary>
    /// <b>A twin is awaited, not polled for.</b> The wait ends when the stream first mentions the target, at once for
    /// one already served, and with <see cref="ObjectDisposedException"/> when the twins close first.
    /// </summary>
    [Fact]
    public async Task Awaiting_a_twin_ends_when_its_target_reports_or_the_twins_close()
    {
        SnmpVariableSample[] history = [Sample("1.3.6.1.2.1.1.5.0", Text("core-1"))];
        SnmpServedTwins served = history.ToAsyncEnumerable().Serve();
        Task<SnmpTwin> never = served.WhenServedAsync("core-9");

        SnmpTwin core1 = await served.WhenServedAsync("core-1").WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal("core-1", core1.Target.Name);
        Assert.Same(core1, await served.WhenServedAsync("CORE-1"));
        Assert.False(never.IsCompleted);

        await served.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => never);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => served.WhenServedAsync("core-9"));
    }

    /// <summary>
    /// <b>A twin enumerates in OID order without sorting to do it.</b> Objects arrive in whatever order a
    /// poll produces them, and a device answers in lexicographic order, so the twin keeps its keys ordered as
    /// they arrive rather than sorting on every read.
    /// </summary>
    [Fact]
    public async Task What_a_twin_holds_comes_back_in_oid_order_however_it_arrived()
    {
        var twin = new SnmpTwin(Core1, Mib);

        await twin.WriteAsync(Sample("1.3.6.1.2.1.2.2.1.2.10", SnmpValue.OctetString("eth10"u8.ToArray())));   // out of order,
        await twin.WriteAsync(Sample("1.3.6.1.2.1.1.5.0", SnmpValue.OctetString("core-1"u8.ToArray())));       // and backwards,
        await twin.WriteAsync(Sample("1.3.6.1.2.1.2.2.1.2.2", SnmpValue.OctetString("eth2"u8.ToArray())));     // and in between
        await twin.WriteAsync(Sample("1.3.6.1.2.1.1.5.0", SnmpValue.OctetString("renamed"u8.ToArray())));      // and again, same object

        Assert.Equal(
            ["1.3.6.1.2.1.1.5.0", "1.3.6.1.2.1.2.2.1.2.2", "1.3.6.1.2.1.2.2.1.2.10"],
            twin.Select(sample => sample.Object.Oid.ToString()));
        Assert.Equal("renamed", twin.First().Value.As<string>());                                   // the latest of it, once
        Assert.Equal(3, twin.Count);
    }

    /// <summary>
    /// <b>Serving a walk of a large twin is a search per step, not a scan.</b> A device answers GETNEXT with
    /// the lexicographic successor, and the twin finds it by binary search over its ordered keys — so a walk
    /// of n objects costs n log n rather than n². The bound is generous on purpose: it is here to fail if the
    /// successor ever goes back to reading every key, not to time a machine.
    /// </summary>
    [Fact]
    public async Task Serving_a_walk_of_a_large_twin_does_not_read_every_object_at_every_step()
    {
        const int Objects = 5000;
        var twin = new SnmpTwin(Core1, Mib);
        for (int i = 1; i <= Objects; i++)
            await twin.WriteAsync(Sample($"1.3.6.1.2.1.2.2.1.2.{i}", SnmpValue.OctetString(System.Text.Encoding.ASCII.GetBytes($"eth{i}"))));

        var agent = new SnmpAgent(twin);
        var anyone = new SnmpRequestContext { SecurityModel = 2, SecurityName = "public", PrincipalVetted = true };
        long walking = System.Diagnostics.Stopwatch.GetTimestamp();
        int stepped = 0;
        Oid at = Oid.Parse("1.3.6.1.2.1.2.2.1.2");
        while (true)
        {
            SnmpMessage? reply = await agent.HandleAsync(
                new SnmpMessage
                {
                    Version = SnmpVersion.V2c,
                    Community = "public",
                    Pdu = new Pdu { Type = PduType.GetNextRequest, RequestId = stepped, Varbinds = [new Varbind(at, SnmpValue.Null)] },
                },
                anyone);

            Varbind next = Assert.Single(reply!.Pdu.Varbinds);
            if (next.Value.IsException) break;
            at = next.Oid;
            stepped++;
        }

        TimeSpan took = System.Diagnostics.Stopwatch.GetElapsedTime(walking);
        Assert.Equal(Objects, stepped);
        Assert.True(
            took < TimeSpan.FromSeconds(5),
            $"serving a walk of {Objects:N0} objects took {took.TotalSeconds:0.0}s, which is what reading every key at every step costs");
    }
}
