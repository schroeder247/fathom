// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Fathom.Snmp;
using Microsoft.Extensions.Time.Testing;
using Xunit;
using Oid = Fathom.Snmp.Oid;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>Context engine discovery</b> (RFC 5343): the snmpEngine group (RFC 3411 §5) answered by the engine that holds the
/// identity, and a manager reading <c>snmpEngineID.0</c> under <c>localEngineID</c> over USM and over TLS.
/// </summary>
public sealed class ContextEngineDiscoveryTests
{
    private static readonly Oid SysDescr = Oid.Parse("1.3.6.1.2.1.1.1.0");
    private static readonly byte[] EngineId = [0x80, 0x00, 0x1f, 0x88, 0x80, 0x0a, 0x0b, 0x0c, 0x0d];

    private static SnmpAgent Data() => new(SnmpVariableSet.From([new Varbind(SysDescr, SnmpValue.OctetString("a switch"u8.ToArray()))], SnmpMib.Default));

    private static SnmpRequestContext Context() => new() { SecurityModel = TsmCodec.SecurityModel, SecurityName = "ops", SecurityLevel = SnmpSecurityLevel.AuthPriv };

    private static SnmpMessage Get(PduType type, params Oid[] objects) => new()
    {
        Version = SnmpVersion.V3,
        Community = string.Empty,
        Pdu = new Pdu { Type = type, RequestId = 7, Varbinds = [.. objects.Select(oid => new Varbind(oid, SnmpValue.Null))] },
    };

    /// <summary>The group's four instances are the identity's ID, boots, time and the engine's message bound; the rest are left as the agent answered.</summary>
    [Fact]
    public async Task The_engine_group_is_answered_from_the_identity()
    {
        var clock = new FakeTimeProvider();
        var identity = new SnmpEngineIdentity(EngineId, 3, clock);
        clock.Advance(TimeSpan.FromSeconds(42));
        ISnmpAgent agent = Data().WithEngine(identity);

        SnmpMessage? answer = await agent.HandleAsync(
            Get(PduType.GetRequest, SnmpEngineGroup.EngineId, SnmpEngineGroup.EngineBoots, SnmpEngineGroup.EngineTime, SnmpEngineGroup.EngineMaxMessageSize, SysDescr, Oid.Parse("1.3.6.1.6.3.10.2.1.5.0")),
            Context(), TestContext.Current.CancellationToken);

        IReadOnlyList<Varbind> bindings = answer!.Pdu.Varbinds;
        Assert.Equal(EngineId, bindings[0].Value.AsBytes().ToArray());
        Assert.Equal(3, (int)bindings[1].Value);
        Assert.Equal(42, (int)bindings[2].Value);
        Assert.Equal(SnmpEngineGroup.UdpMaxMessageSize, (int)bindings[3].Value);
        Assert.Equal("a switch", (string)bindings[4].Value);
        Assert.True(bindings[5].Value.IsException);   // past the group: the agent's own answer
    }

    /// <summary>Walks include the engine group. Explicit agent data has priority.</summary>
    [Fact]
    public async Task The_engine_group_is_walkable_and_respects_explicit_values()
    {
        var identity = new SnmpEngineIdentity(EngineId, 1, TimeProvider.System);
        var mine = new SnmpAgent(SnmpVariableSet.From([new Varbind(SnmpEngineGroup.EngineBoots, SnmpValue.Integer(99))], SnmpMib.Default));

        SnmpMessage? kept = await mine.WithEngine(identity).HandleAsync(Get(PduType.GetRequest, SnmpEngineGroup.EngineBoots), Context(), TestContext.Current.CancellationToken);
        SnmpMessage? next = await Data().WithEngine(identity).HandleAsync(Get(PduType.GetNextRequest, Oid.Parse("1.3.6.1.6.3.10.2.1")), Context(), TestContext.Current.CancellationToken);

        Assert.Equal(99, (int)Assert.Single(kept!.Pdu.Varbinds).Value);
        Assert.Equal(SnmpEngineGroup.EngineId, Assert.Single(next!.Pdu.Varbinds).Oid);
        Assert.Throws<ArgumentOutOfRangeException>(() => Data().WithEngine(identity, maxMessageSize: 100));
    }

    /// <summary>An exchange that hands each request to a USM engine in front of an agent, as a listener does.</summary>
    private sealed class Engine(UsmEngine usm, ISnmpAgent agent) : ISnmpExchange
    {
        public async ValueTask<ReadOnlyMemory<byte>> ExchangeAsync(ReadOnlyMemory<byte> request, int requestId, IPEndPoint target, TimeSpan timeout, CancellationToken cancellationToken = default)
            => await usm.ProcessAsync(request, agent, cancellationToken) is { } answer
                ? answer
                : throw new SnmpUnreachableException(SnmpUnreachableReason.NoAnswer, target, "the engine sent nothing");

        public ValueTask SendAsync(ReadOnlyMemory<byte> datagram, IPEndPoint target, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>Over USM the engine answers the group itself, under VACM too: the ID it discovers is the one its messages carry.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Engine_discovery_obeys_the_read_view(bool granted)
    {
        UsmUser ops = UsmUsers.Define("ops", u => u.WithAuth(AuthProtocol.HmacSha256, "auth-pass-1234").WithPriv(PrivProtocol.Aes128, "priv-pass-1234"));
        ISnmpAgent gated = Data().WithVacm(new Vacm()
            .AddPrincipal(3, "ops", "ops")
            .AddView("system", granted ? "1.3.6.1.6.3.10.2.1" : "1.3.6.1.2.1.1")
            .Grant("ops", readView: "system", securityLevel: SnmpSecurityLevel.AuthPriv));
        await using var channel = new V3SnmpChannel(
            new Engine(new UsmEngine(EngineId, [ops]), gated), RandomRequestIds.Shared, new CounterSaltSource(), new UsmEngineCache(),
            new SnmpTarget { Name = "core-1", EndPoint = new IPEndPoint(IPAddress.Loopback, 161), User = ops, Retries = 0 });

        byte[]? discovered = await channel.ContextEngineIdAsync(TestContext.Current.CancellationToken);

        if (granted) Assert.Equal(EngineId, discovered);
        else Assert.Null(discovered);
    }

    /// <summary>
    /// After a silence the cache says which it was, with no traffic: a device nobody discovered, one that is alive and did not
    /// take the user, or one that did.
    /// </summary>
    [Theory]
    [InlineData("auth-pass-1234", true)]
    [InlineData("the-wrong-one", false)]
    public async Task What_is_known_of_an_engine_is_asked_without_asking_it(string passphrase, bool accepted)
    {
        UsmUser ops = UsmUsers.Define("ops", u => u.WithAuth(AuthProtocol.HmacSha256, "auth-pass-1234"));
        UsmUser mine = UsmUsers.Define("ops", u => u.WithAuth(AuthProtocol.HmacSha256, passphrase));
        var at = new IPEndPoint(IPAddress.Loopback, 161);
        using var engines = new UsmEngineCache();
        await using var channel = new V3SnmpChannel(
            new Engine(new UsmEngine(EngineId, [ops]), Data()), RandomRequestIds.Shared, new CounterSaltSource(), engines,
            new SnmpTarget { Name = "core-1", EndPoint = at, User = mine, Retries = 0 });
        Assert.False(engines.TryGetValue(at, mine, out _));

        Exception? refused = await Record.ExceptionAsync(async () => await channel.GetVariablesAsync(["sysDescr.0"], cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal(accepted, refused is null);
        Assert.True(engines.TryGetValue(at, mine, out EngineEntry? engine));
        Assert.Equal(EngineId, engine.EngineId.ToArray());
        Assert.Equal(accepted, engine.IsAuthenticated);
    }

    private static X509Certificate2 Certificate(string subject)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using X509Certificate2 made = new CertificateRequest(subject, key, HashAlgorithmName.SHA256)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pkcs12), null);
    }

    /// <summary>
    /// Over TLS the manager asks under <c>localEngineID</c> and learns the engine; an agent that does not know its engine
    /// says so as no ID, and a codec naming the discovered engine reads on.
    /// </summary>
    [Fact]
    public async Task A_tls_manager_discovers_the_context_engine_and_names_it()
    {
        using X509Certificate2 server = Certificate("CN=agent");
        using X509Certificate2 client = Certificate("CN=manager");
        var map = new SnmpTlsCertificateMap().Add(SnmpTlsCertificateMap.FingerprintOf(client), SnmpTlsMapping.Specified, "ops");
        Func<IPEndPoint, System.Net.Security.SslClientAuthenticationOptions> options = _ => SnmpTls.Client(client, SnmpTls.Expect(SnmpTlsCertificateMap.FingerprintOf(server)));
        await using var known = new TlsSnmpListener(Data().WithEngine(new SnmpEngineIdentity(EngineId, 1, TimeProvider.System)), new IPEndPoint(IPAddress.Loopback, 0), server, map);
        await using var unknown = new TlsSnmpListener(Data(), new IPEndPoint(IPAddress.Loopback, 0), server, map);
        await using var exchange = new TlsSnmpExchange(options);
        static SnmpTarget Target(IPEndPoint at) => new() { Name = "tls", EndPoint = at, Retries = 0, Timeout = TimeSpan.FromSeconds(5) };

        await using var discovering = new SnmpChannel(Target(known.EndPoint), exchange, new TsmCodec());
        byte[]? discovered = await discovering.ContextEngineIdAsync(TestContext.Current.CancellationToken);
        await using var named = new SnmpChannel(Target(known.EndPoint), exchange, new TsmCodec(contextEngineId: discovered));
        SnmpVariableSet read = await named.GetVariablesAsync([SysDescr.ToString()], cancellationToken: TestContext.Current.CancellationToken);
        await using var silent = new SnmpChannel(Target(unknown.EndPoint), exchange, new TsmCodec());

        Assert.Equal(EngineId, discovered);
        Assert.Equal("a switch", read.Get<string>(SysDescr.ToString()));
        Assert.Null(await silent.ContextEngineIdAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// An agent as net-snmp is (beta PROTO-002): <c>localEngineID</c> is taken only in RFC 5343's probe, and any other
    /// request naming it is dropped. Each request it heard is kept, with the context engine it named.
    /// </summary>
    private sealed class NetSnmpLike(byte[]? engine, bool strict = true) : ISnmpExchange
    {
        public List<(PduType Type, byte[] ContextEngine)> Heard { get; } = [];

        public ValueTask<ReadOnlyMemory<byte>> ExchangeAsync(ReadOnlyMemory<byte> request, int requestId, IPEndPoint target, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            V3Message message = TsmCodec.Decode(request);
            ScopedPdu scoped = message.ScopedPdu!;
            lock (Heard) Heard.Add((scoped.Pdu.Type, scoped.ContextEngineId.ToArray()));
            bool local = scoped.ContextEngineId.Span.SequenceEqual(TsmCodec.LocalEngineId.Span);
            bool probe = scoped.Pdu.Varbinds is [{ } only] && only.Oid == SnmpEngineGroup.EngineId;
            if (strict && local && !probe)
                throw new SnmpUnreachableException(SnmpUnreachableReason.NoAnswer, target, "an odd context engineID probe: dropped");
            IReadOnlyList<Varbind> answer = probe
                ? [new Varbind(SnmpEngineGroup.EngineId, engine is null ? SnmpValue.Exception(SmiType.NoSuchObject) : SnmpValue.OctetString(engine))]
                : [.. scoped.Pdu.Varbinds.Select(asked => new Varbind(asked.Oid, SnmpValue.OctetString("a switch"u8.ToArray())))];
            return ValueTask.FromResult<ReadOnlyMemory<byte>>(TsmCodec.Encode(message with
            {
                Reportable = false,
                ScopedPdu = scoped with { Pdu = scoped.Pdu with { Type = PduType.Response, Varbinds = answer } },
            }));
        }

        public ValueTask SendAsync(ReadOnlyMemory<byte> datagram, IPEndPoint target, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>
    /// A TSM channel discovers the agent's context engine before its first request, once however many requests wait, and
    /// names it from then on (beta PROTO-002: net-snmp dropped every request that named <c>localEngineID</c>).
    /// </summary>
    [Fact]
    public async Task A_tsm_channel_discovers_the_context_engine_before_its_first_request()
    {
        var agent = new NetSnmpLike(EngineId);
        var codec = new TsmCodec();
        await using var channel = new SnmpChannel(new SnmpTarget { Name = "snmpd", EndPoint = new IPEndPoint(IPAddress.Loopback, 10161), Retries = 0 }, agent, codec);

        SnmpVariableSet[] reads = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ =>
            channel.GetVariablesAsync([SysDescr.ToString()], cancellationToken: TestContext.Current.CancellationToken).AsTask()));

        Assert.All(reads, read => Assert.Equal("a switch", read.Get<string>(SysDescr.ToString())));
        Assert.Equal(EngineId, codec.ContextEngineId.ToArray());
        Assert.Single(agent.Heard, heard => heard.ContextEngine.AsSpan().SequenceEqual(TsmCodec.LocalEngineId.Span));
        Assert.All(agent.Heard.Skip(1), heard => Assert.Equal(EngineId, heard.ContextEngine));
    }

    /// <summary>An agent that serves no <c>snmpEngineID</c> is addressed by <c>localEngineID</c>, as it was, after asking once.</summary>
    [Fact]
    public async Task An_agent_without_an_engine_id_is_addressed_by_local_engine_id()
    {
        var agent = new NetSnmpLike(null, strict: false);
        var codec = new TsmCodec();
        await using var channel = new SnmpChannel(new SnmpTarget { Name = "fathom", EndPoint = new IPEndPoint(IPAddress.Loopback, 10161), Retries = 0 }, agent, codec);

        _ = await channel.GetVariablesAsync([SysDescr.ToString()], cancellationToken: TestContext.Current.CancellationToken);
        SnmpVariableSet again = await channel.GetVariablesAsync([SysDescr.ToString()], cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal("a switch", again.Get<string>(SysDescr.ToString()));
        Assert.Equal(TsmCodec.LocalEngineId.ToArray(), codec.ContextEngineId.ToArray());
        Assert.Equal(3, agent.Heard.Count);                                                        // one probe, two reads
    }

    [Fact]
    public async Task A_hidden_engine_instance_is_absent_from_get_and_next()
    {
        var identity = new SnmpEngineIdentity(EngineId, 1);
        ISnmpAgent agent = Data().WithEngine(identity);
        SnmpRequestContext hidden = Context() with { ReadView = oid => oid != SnmpEngineGroup.EngineId };
        SnmpMessage? get = await agent.HandleAsync(Get(PduType.GetRequest, SnmpEngineGroup.EngineId), hidden, TestContext.Current.CancellationToken);
        SnmpMessage? next = await agent.HandleAsync(Get(PduType.GetNextRequest, Oid.Parse("1.3.6.1.6.3.10.2.1")), hidden, TestContext.Current.CancellationToken);
        Assert.Equal(SmiType.NoSuchObject, Assert.Single(get!.Pdu.Varbinds).Value.Type);
        Assert.Equal(SnmpEngineGroup.EngineBoots, Assert.Single(next!.Pdu.Varbinds).Oid);
    }

    [Fact]
    public void A_remote_clock_near_the_limit_does_not_wrap()
    {
        var clock = new FakeTimeProvider();
        var entry = new EngineEntry(EngineId, 7, int.MaxValue - 10, clock.GetTimestamp(), default, default);
        clock.Advance(TimeSpan.FromSeconds(20));
        Assert.Equal(int.MaxValue, entry.CurrentTime(clock));
    }
}
