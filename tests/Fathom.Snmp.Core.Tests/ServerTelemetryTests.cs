// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Fathom.Snmp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Xunit;
using Oid = Fathom.Snmp.Oid;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>What the serving side says of itself</b>: a span and a duration for each request an agent answers, over every
/// transport; a count of what a listener would not take; notifications sent, received and lost; and the sessions beneath
/// TCP, TLS and DTLS.
/// </summary>
public sealed class ServerTelemetryTests : IAsyncDisposable
{
    private static readonly ActivitySource Callers = new(nameof(ServerTelemetryTests));
    private static readonly Oid Name = Oid.Parse("1.3.6.1.2.1.1.5.0");
    private static readonly Oid LinkDown = Oid.Parse("1.3.6.1.6.3.1.1.5.3");
    private static readonly IPEndPoint Loopback = new(IPAddress.Loopback, 0);

    private readonly List<Activity> _stopped = [];
    private readonly ActivityListener _listener;
    private readonly ServiceProvider _services = new ServiceCollection().AddMetrics().BuildServiceProvider();
    private readonly IMeterFactory _meters;
    private readonly FathomMetrics _metrics;

    public ServerTelemetryTests()
    {
        _listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name is "Fathom.Snmp.Core" or FathomTracing.SessionsSourceName or nameof(ServerTelemetryTests),
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity => { lock (_stopped) _stopped.Add(activity); },
        };
        ActivitySource.AddActivityListener(_listener);
        _meters = _services.GetRequiredService<IMeterFactory>();
        _metrics = new FathomMetrics(_meters);
    }

    public async ValueTask DisposeAsync()
    {
        _listener.Dispose();
        await _services.DisposeAsync();
    }

    private MetricCollector<T> Collect<T>(string instrument) where T : struct => new(_meters, FathomMetrics.MeterName, instrument);

    // Every span in the process is heard, so a test's are found by the port only it uses.
    private async Task<Activity[]> SpansAsync(int port, ActivityKind kind, int count)
    {
        for (int i = 0; ; i++)
        {
            lock (_stopped)
            {
                Activity[] found = [.. _stopped.Where(a => a.Kind == kind && Equals(a.GetTagItem(FathomTelemetryNames.TagServerPort), port))];
                if (found.Length >= count || i == 500) return found;
            }

            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    private static SnmpAgent Agent() => new(SnmpVariableSet.From([new Varbind(Name, SnmpValue.OctetString("core-1"))], SnmpMib.Default), community: "secret");

    private static X509Certificate2 Certificate(string subject)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using X509Certificate2 made = new CertificateRequest(subject, key, HashAlgorithmName.SHA256)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pkcs12), null);
    }

    private static SnmpTlsCertificateMap Admit(X509Certificate2 peer)
        => new SnmpTlsCertificateMap().Add(SnmpTlsCertificateMap.FingerprintOf(peer), SnmpTlsMapping.Specified, "ops");

    /// <summary>An answered request is a server span and a duration; an error-status is an answer, tagged and not in error.</summary>
    [Fact]
    public async Task A_request_answered_is_a_server_span_and_a_duration()
    {
        using MetricCollector<double> served = Collect<double>(FathomTelemetryNames.ServerOperationDuration);
        UdpSnmpListener device;
        using (Callers.StartActivity("whoever starts it")) device = new UdpSnmpListener(Agent(), Loopback, metrics: _metrics);
        await using UdpSnmpListener listening = device;
        await using var engine = new SnmpEngine(metrics: _metrics);
        await using ISnmpChannel channel = engine.CreateChannel(new SnmpTarget { Name = "core-1", EndPoint = device.EndPoint, Community = "secret" });

        Assert.Single(await channel.GetAsync([Name]).ToListAsync(TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<SnmpErrorException>(async () => await channel.SetAsync([new Varbind(Name, SnmpValue.OctetString("x"))]).ToListAsync());

        Activity[] spans = await SpansAsync(device.EndPoint.Port, ActivityKind.Server, 2);
        Assert.Equal(["SNMP get", "SNMP set"], spans.Select(a => a.OperationName));
        Assert.All(spans, span =>
        {
            Assert.Null(span.ParentId);                                                          // a trace of its own, not whoever started the listener
            Assert.Equal("2c", span.GetTagItem(FathomTelemetryNames.TagVersion));
            Assert.Equal("127.0.0.1", span.GetTagItem(FathomTelemetryNames.TagClientAddress));
            Assert.Equal(ActivityStatusCode.Unset, span.Status);
            Assert.DoesNotContain(span.TagObjects, tag => tag.Value is string text && text.Contains("secret", StringComparison.Ordinal));
        });
        Assert.NotNull(spans[1].GetTagItem(FathomTelemetryNames.TagErrorType));
        IReadOnlyList<CollectedMeasurement<double>> durations = served.GetMeasurementSnapshot();
        Assert.Equal(["get", "set"], durations.Select(m => m.Tags[FathomTelemetryNames.TagOperation]));
        Assert.Equal([null, spans[1].GetTagItem(FathomTelemetryNames.TagErrorType)], durations.Select(m => m.Tags.GetValueOrDefault(FathomTelemetryNames.TagErrorType)));
    }

    /// <summary>What a listener would not take is counted by why: a community it does not know, noise, and a v3 message it has no engine for.</summary>
    [Fact]
    public async Task What_a_listener_refuses_is_counted_by_why()
    {
        using MetricCollector<long> refused = Collect<long>(FathomTelemetryNames.ServerRejected);
        await using var device = new UdpSnmpListener(Agent(), Loopback, metrics: _metrics);
        await using var engine = new SnmpEngine(metrics: _metrics);
        var target = new SnmpTarget { Name = "core-1", EndPoint = device.EndPoint, Community = "wrong", Retries = 0, Timeout = TimeSpan.FromMilliseconds(200) };

        await using ISnmpChannel channel = engine.CreateChannel(target);
        await Assert.ThrowsAsync<SnmpUnreachableException>(async () => await channel.GetAsync([Name]).ToListAsync());
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        await socket.SendToAsync(new byte[] { 0x30, 0x03, 0x02, 0x01, 0x01 }, device.EndPoint, TestContext.Current.CancellationToken);
        await refused.WaitForMeasurementsAsync(2, TimeSpan.FromSeconds(10));
        await using ISnmpChannel v3 = engine.CreateChannel(target with { Version = SnmpVersion.V3, User = new UsmUser { UserName = "ops" } });
        await Assert.ThrowsAsync<SnmpUnreachableException>(async () => await v3.GetAsync([Name]).ToListAsync());
        await refused.WaitForMeasurementsAsync(3, TimeSpan.FromSeconds(10));

        Assert.Equal(["declined", "undecodable", "no_engine"], refused.GetMeasurementSnapshot().Select(m => m.Tags[FathomTelemetryNames.TagErrorType]));
    }

    /// <summary>
    /// A trap is a producer span and a count where it is sent, a consumer span and a count where it is received, and what is
    /// received carries the span a reader links its own to.
    /// </summary>
    [Fact]
    public async Task A_notification_is_measured_where_it_is_sent_and_where_it_arrives()
    {
        using MetricCollector<long> sent = Collect<long>(FathomTelemetryNames.NotificationSent);
        using MetricCollector<long> arrived = Collect<long>(FathomTelemetryNames.NotificationReceived);
        await using var receiver = new UdpSnmpNotificationReceiver(Loopback, metrics: _metrics);
        await using var exchange = new UdpSnmpExchange();
        var sender = new SnmpNotificationSender(exchange, new BerSnmpCodec(), RandomRequestIds.Shared, new SnmpTarget { Name = "nms", EndPoint = receiver.EndPoint }, metrics: _metrics);

        Assert.True(await SnmpNotifications.Trap(LinkDown, sender).SendAsync(TestContext.Current.CancellationToken));
        Assert.True(await SnmpNotifications.Inform(LinkDown, sender).SendAsync(TestContext.Current.CancellationToken));
        List<SnmpNotification> received = await receiver.Take(2).ToListAsync(TestContext.Current.CancellationToken);

        Activity[] producers = await SpansAsync(receiver.EndPoint.Port, ActivityKind.Producer, 2);
        Activity[] consumers = await SpansAsync(receiver.EndPoint.Port, ActivityKind.Consumer, 2);
        Assert.Equal(["SNMP trap", "SNMP inform"], producers.Select(a => a.OperationName));
        Assert.Equal(["SNMP trap", "SNMP inform"], consumers.Select(a => a.OperationName));
        Assert.All([.. producers, .. consumers], span => Assert.Equal(LinkDown.ToString(), span.GetTagItem(FathomTelemetryNames.TagTrapOid)));
        Assert.Equal(consumers.Select(a => a.Context), received.Select(n => n.ReceiveContext));
        Assert.Equal(["trap", "inform"], sent.GetMeasurementSnapshot().Select(m => m.Tags[FathomTelemetryNames.TagOperation]));
        Assert.Equal(["trap", "inform"], arrived.GetMeasurementSnapshot().Select(m => m.Tags[FathomTelemetryNames.TagOperation]));
    }

    /// <summary>An inform nobody acknowledges is one failed send with its retransmits on it.</summary>
    [Fact]
    public async Task An_unacknowledged_inform_is_a_failed_send()
    {
        using MetricCollector<long> sent = Collect<long>(FathomTelemetryNames.NotificationSent);
        using var deaf = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        deaf.Bind(Loopback);
        var manager = (IPEndPoint)deaf.LocalEndPoint!;
        await using var exchange = new UdpSnmpExchange();
        var sender = new SnmpNotificationSender(
            exchange, new BerSnmpCodec(), RandomRequestIds.Shared, new SnmpTarget { Name = "nms", EndPoint = manager, Retries = 1, Timeout = TimeSpan.FromMilliseconds(50) }, metrics: _metrics);

        Assert.False(await SnmpNotifications.Inform(LinkDown, sender).SendAsync(TestContext.Current.CancellationToken));

        Activity inform = Assert.Single(await SpansAsync(manager.Port, ActivityKind.Producer, 1));
        Assert.Equal(ActivityStatusCode.Error, inform.Status);
        Assert.Equal(FathomTelemetryNames.EventRetransmit, Assert.Single(inform.Events).Name);
        Assert.Equal(FathomErrorType.Timeout, Assert.Single(sent.GetMeasurementSnapshot()).Tags[FathomTelemetryNames.TagErrorType]);
    }

    /// <summary>v3 notifications are measured as the others are, and what a policy drops is counted.</summary>
    [Fact]
    public async Task A_v3_notification_is_measured_and_a_dropped_one_is_counted()
    {
        using MetricCollector<long> arrived = Collect<long>(FathomTelemetryNames.NotificationReceived);
        using MetricCollector<long> dropped = Collect<long>(FathomTelemetryNames.NotificationDropped);
        UsmUser ops = UsmUsers.Define("ops", u => u.WithAuth(AuthProtocol.HmacSha256, "auth-pass-1234").WithPriv(PrivProtocol.Aes128, "priv-pass-1234"));
        await using var receiver = new UdpSnmpNotificationReceiver(
            Loopback, policy: FathomStreamPolicy.DropOldest(1), usm: new UsmEngine(SnmpEngineIdentity.Create(99999).EngineId.ToArray(), [ops], engineBoots: 1), metrics: _metrics);
        await using var exchange = new UdpSnmpExchange();
        await using var sender = new V3SnmpNotificationSender(
            exchange, RandomRequestIds.Shared, new CounterSaltSource(), SnmpEngineIdentity.Create(99999),
            new SnmpTarget { Name = "nms", EndPoint = receiver.EndPoint, Version = SnmpVersion.V3, User = ops }, metrics: _metrics);

        Assert.True(await SnmpNotifications.Trap(LinkDown).SendAsync(sender, TestContext.Current.CancellationToken));
        Assert.True(await SnmpNotifications.Inform(LinkDown).SendAsync(sender, TestContext.Current.CancellationToken));
        await dropped.WaitForMeasurementsAsync(1, TimeSpan.FromSeconds(10));

        Assert.Equal(["trap", "inform"], arrived.GetMeasurementSnapshot().Select(m => m.Tags[FathomTelemetryNames.TagOperation]));
        Assert.All(arrived.GetMeasurementSnapshot(), m => Assert.Equal("3", m.Tags[FathomTelemetryNames.TagVersion]));
        Assert.Equal(["SNMP trap", "SNMP inform"], (await SpansAsync(receiver.EndPoint.Port, ActivityKind.Consumer, 2)).Select(a => a.OperationName));
    }

    /// <summary>
    /// A session is set up once and used by many operations: one trace of its own on each side, which every operation
    /// links to, and one more open session on each side until it ends. The same over TCP, TLS and DTLS.
    /// </summary>
    [Theory]
    [InlineData("tcp")]
    [InlineData("tls")]
    [InlineData("dtls")]
    public async Task A_session_is_a_trace_of_its_own_that_its_operations_link_to(string transport)
    {
        using MetricCollector<double> setups = Collect<double>(FathomTelemetryNames.SessionSetupDuration);
        using MetricCollector<int> active = Collect<int>(FathomTelemetryNames.SessionActive);
        using X509Certificate2 server = Certificate("CN=agent"), client = Certificate("CN=ops");
        SnmpAgent agent = new(SnmpVariableSet.From([new Varbind(Name, SnmpValue.OctetString("core-1"))], SnmpMib.Default));
        await using ISnmpListener device = transport switch
        {
            "tcp" => new TcpSnmpListener(agent, Loopback, metrics: _metrics),
            "tls" => new TlsSnmpListener(agent, Loopback, server, Admit(client), metrics: _metrics),
            _ => new DtlsSnmpListener(agent, Loopback, server, Admit(client), metrics: _metrics),
        };
        ISnmpExchange exchange = transport switch
        {
            "tcp" => new TcpSnmpExchange(metrics: _metrics),
            "tls" => new TlsSnmpExchange(_ => SnmpTls.Client(client, SnmpTls.Expect(SnmpTlsCertificateMap.FingerprintOf(server))), metrics: _metrics),
            _ => new DtlsSnmpExchange(_ => SnmpTls.Client(client, SnmpTls.Expect(SnmpTlsCertificateMap.FingerprintOf(server))), metrics: _metrics),
        };
        var target = new SnmpTarget { Name = "core-1", EndPoint = device.EndPoint, Version = transport == "tcp" ? SnmpVersion.V2c : SnmpVersion.V3, Timeout = TimeSpan.FromSeconds(10) };
        await using (exchange)
        {
            await using var channel = new SnmpChannel(target, exchange, transport == "tcp" ? new BerSnmpCodec() : new TsmCodec(), metrics: _metrics);
            using Activity caller = Callers.StartActivity("caller")!;
            Assert.Single(await channel.GetAsync([Name]).ToListAsync(TestContext.Current.CancellationToken));
            Assert.Single(await channel.GetAsync([Name]).ToListAsync(TestContext.Current.CancellationToken));

            Activity[] clients = await SpansAsync(device.EndPoint.Port, ActivityKind.Client, transport == "tcp" ? 3 : 4);
            Activity setup = Assert.Single(clients, a => a.OperationName == "SNMP session_setup");
            Activity[] gets = [.. clients.Where(a => a.OperationName == "SNMP get")];
            Assert.Equal(2, gets.Length);
            Assert.All(gets, get => Assert.Equal(setup.Context, Assert.Single(get.Links).Context));
            Assert.NotEqual(caller.TraceId, setup.TraceId);
            Assert.Null(setup.ParentId);
            // Over TLS and DTLS the first request is the channel's own question of which engine it speaks to.
            Activity opener = transport == "tcp" ? gets[0] : Assert.Single(clients, a => a.OperationName == "SNMP discover");
            Assert.Equal(opener.Context, Assert.Single(setup.Links).Context);
            Assert.Equal(transport, setup.GetTagItem(FathomTelemetryNames.TagSessionTransport));

            active.RecordObservableInstruments();
            Assert.Equal([(transport, "client", 1), (transport, "server", 1)], Sessions(active));
        }

        Assert.Equal(["client", "server"], setups.GetMeasurementSnapshot().Select(m => (string)m.Tags[FathomTelemetryNames.TagSessionRole]!).Order(StringComparer.Ordinal));
        for (int i = 0; i < 500; i++)
        {
            active.Clear();
            active.RecordObservableInstruments();
            if (Sessions(active).All(session => session.Item3 == 0)) return;
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        Assert.All(Sessions(active), session => Assert.Equal(0, session.Item3));
    }

    private static (string, string, int)[] Sessions(MetricCollector<int> active) =>
        [.. active.GetMeasurementSnapshot().Select(m => ((string)m.Tags[FathomTelemetryNames.TagSessionTransport]!, (string)m.Tags[FathomTelemetryNames.TagSessionRole]!, m.Value)).Order()];

    /// <summary>A session that could not be set up is a duration with why, and its span is in error.</summary>
    [Fact]
    public async Task A_session_refused_is_a_failed_setup()
    {
        using MetricCollector<double> setups = Collect<double>(FathomTelemetryNames.SessionSetupDuration);
        using X509Certificate2 server = Certificate("CN=agent"), client = Certificate("CN=ops"), other = Certificate("CN=other");
        await using var device = new TlsSnmpListener(Agent(), Loopback, server, Admit(client));
        await using var exchange = new TlsSnmpExchange(_ => SnmpTls.Client(client, SnmpTls.Expect(SnmpTlsCertificateMap.FingerprintOf(other))), metrics: _metrics);
        await using var channel = new SnmpChannel(new SnmpTarget { Name = "core-1", EndPoint = device.EndPoint, Version = SnmpVersion.V3 }, exchange, new TsmCodec(), metrics: _metrics);

        await Assert.ThrowsAsync<SnmpUnreachableException>(async () => await channel.GetAsync([Name]).ToListAsync());

        Activity setup = Assert.Single(await SpansAsync(device.EndPoint.Port, ActivityKind.Client, 2), a => a.OperationName == "SNMP session_setup");
        Assert.Equal(ActivityStatusCode.Error, setup.Status);
        Assert.Equal(typeof(System.Security.Authentication.AuthenticationException).FullName, Assert.Single(setups.GetMeasurementSnapshot()).Tags[FathomTelemetryNames.TagErrorType]);
    }

    /// <summary>
    /// <b>Nothing listens in silence.</b> Every listener and receiver a Fathom package ships takes the metrics it measures on,
    /// so one added later cannot be left out of them unnoticed.
    /// </summary>
    [Fact]
    public void Every_listener_and_receiver_the_packages_ship_takes_its_metrics()
    {
        Type[] serving = [.. new[] { typeof(SnmpEngine).Assembly, typeof(DtlsSnmpListener).Assembly }
            .SelectMany(assembly => assembly.GetExportedTypes())
            .Where(type => type is { IsClass: true, IsAbstract: false } && (typeof(ISnmpListener).IsAssignableFrom(type) || typeof(ISnmpNotificationReceiver).IsAssignableFrom(type)))
            .Where(type => type.GetConstructors().Length > 0)];

        Assert.Contains(typeof(DtlsSnmpNotificationReceiver), serving);
        Assert.All(serving, type => Assert.Contains(type.GetConstructors(), made => made.GetParameters().Any(parameter => parameter.ParameterType == typeof(FathomMetrics))));
    }
}
