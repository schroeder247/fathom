// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Testing;
using Xunit;
using Fathom.Tests;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>SNMPv3 end to end, through the streaming channel.</b> Engine discovery, authentication, privacy and
/// the time-sync Report — against an agent double that speaks real USM, so the assertions are about the
/// protocol rather than about a mock's expectations.
/// </summary>
public class V3ChannelTests
{
    private static readonly IPEndPoint Agent = new(IPAddress.Loopback, 161);
    private static readonly byte[] EngineId = [0x80, 0x00, 0x1f, 0x88, 0x80, 0x01, 0x02, 0x03, 0x04];

    private static SnmpTarget Target(UsmUser user) => new()
    {
        Name = "core-1",
        EndPoint = Agent,
        Version = SnmpVersion.V3,
        User = user,
        Timeout = TimeSpan.FromSeconds(2),
    };

    private static UsmUser AuthPriv() => UsmUsers.Define("operator", u => u
        .WithAuth(AuthProtocol.HmacSha256, "auth-pass-1234")
        .WithPriv(PrivProtocol.Aes128, "priv-pass-1234"));

    /// <summary>
    /// The authoritative side, in one class: it answers discovery with a Report carrying its engine id, and
    /// answers everything else under the same user's localized keys.
    /// </summary>
    private sealed class V3Agent(UsmUser user) : ISnmpExchange
    {
        public int Discoveries { get; private set; }
        public int Requests { get; private set; }
        public int Boots { get; set; } = 7;
        public int Time { get; set; } = 1234;

        /// <summary>The msgMaxSize this engine says it can take (RFC 3412 §6.2); every message it sends carries it.</summary>
        public int MaxSize { get; set; } = 65507;

        /// <summary>The size of every authenticated request it was sent, in order.</summary>
        public List<int> RequestSizes { get; } = [];

        /// <summary>The max-repetitions of every GETBULK it was sent, in order.</summary>
        public List<int> Repetitions { get; } = [];

        public int BulkLimit { get; init; } = int.MaxValue;

        /// <summary>Refuse the first authenticated request with a time-sync Report, as a rebooted agent does.</summary>
        public bool DemandResync { get; set; }

        /// <summary>Refuse every authenticated request with a time-sync Report: an engine that will never agree.</summary>
        public bool AlwaysResync { get; set; }

        private bool _resyncSent;

        public ValueTask<ReadOnlyMemory<byte>> ExchangeAsync(
            ReadOnlyMemory<byte> request, int requestId, IPEndPoint target, TimeSpan timeout, CancellationToken ct)
        {
            UsmCredentials credentials = Credentials();
            V3Message message = V3Codec.Decode(request, _ => credentials, out bool authenticated, out _);

            // RFC 3414 §4: an empty engine id is discovery, and the Report that answers it is unsigned by
            // construction -- the manager holds no key it could have signed with yet.
            if (message.Security.EngineId.Length == 0)
            {
                Discoveries++;
                return ValueTask.FromResult<ReadOnlyMemory<byte>>(Report(
                    message, UsmStats.UnknownEngineIds, new UsmCredentials { UserName = string.Empty }, signed: false));
            }

            Assert.True(authenticated, "an agent must not accept an unauthenticated request from an auth user");
            Requests++;
            RequestSizes.Add(request.Length);

            if (AlwaysResync || (DemandResync && !_resyncSent))
            {
                _resyncSent = true;
                return ValueTask.FromResult<ReadOnlyMemory<byte>>(
                    Report(message, UsmStats.NotInTimeWindows, credentials, signed: true));
            }

            Pdu asked = message.ScopedPdu!.Pdu;
            if (asked.Type == PduType.GetBulkRequest)
            {
                Repetitions.Add(asked.MaxRepetitions);
                if (asked.MaxRepetitions > BulkLimit)
                    return ValueTask.FromResult<ReadOnlyMemory<byte>>(Encode(message, new ScopedPdu
                    {
                        ContextEngineId = EngineId,
                        Pdu = asked with { Type = PduType.Response, Status = SnmpErrorStatus.TooBig, ErrorIndex = 0, Varbinds = [] },
                    }, credentials));
            }
            Varbind[] answers = asked.Type switch
            {
                // A bulk answer: the successors of the one asked, as many as it asked for (RFC 3416 §4.2.3).
                PduType.GetBulkRequest => [.. Enumerable.Range(1, Math.Max(1, asked.MaxRepetitions)).Select(depth => Answer(asked.Varbinds[0].Oid.Append((uint)depth)))],
                PduType.GetNextRequest => [.. asked.Varbinds.Select(v => Answer(Next(v.Oid)))],
                _ => [.. asked.Varbinds.Select(v => Answer(v.Oid))],
            };

            return ValueTask.FromResult<ReadOnlyMemory<byte>>(Encode(message, new ScopedPdu
            {
                ContextEngineId = EngineId,
                Pdu = asked with { Type = PduType.Response, ErrorStatus = 0, ErrorIndex = 0, Varbinds = answers },
            }, credentials));
        }

        private static Varbind Answer(Oid oid) => new(oid, SnmpValue.OctetString(System.Text.Encoding.ASCII.GetBytes($"v3:{oid}")));

        private static Oid Next(Oid oid) => oid.Append(1);

        private byte[] Report(V3Message request, Oid counter, UsmCredentials credentials, bool signed)
            => Encode(
                request with { SecurityLevel = signed ? request.SecurityLevel : SnmpSecurityLevel.NoAuthNoPriv },
                new ScopedPdu
                {
                    ContextEngineId = EngineId,
                    Pdu = new Pdu
                    {
                        Type = PduType.Report,
                        RequestId = request.ScopedPdu?.Pdu.RequestId ?? 0,
                        Varbinds = [new Varbind(counter, SnmpValue.Counter32(1))],
                    },
                },
                credentials);

        private byte[] Encode(V3Message request, ScopedPdu payload, UsmCredentials credentials)
            => V3Codec.Encode(
                new V3Message
                {
                    MessageId = request.MessageId,
                    MaxSize = MaxSize,
                    SecurityLevel = request.SecurityLevel,
                    Security = new UsmSecurityParameters
                    {
                        EngineId = EngineId,
                        EngineBoots = Boots,
                        EngineTime = Time,
                        UserName = credentials.UserName,
                    },
                    ScopedPdu = payload,
                },
                credentials,
                stackalloc byte[8]);

        private UsmCredentials Credentials() => new()
        {
            UserName = user.UserName,
            Auth = user.Auth,
            Priv = user.Priv,
            AuthKey = user.Auth is AuthProtocol.None
                ? Array.Empty<byte>()
                : UsmCrypto.PasswordToKey(user.Auth, user.AuthPassword, EngineId),
            PrivKey = user.Priv is PrivProtocol.None
                ? Array.Empty<byte>()
                : UsmCrypto.DerivePrivKey(user.Auth, user.Priv, user.PrivPassword, EngineId),
        };

        public List<ReadOnlyMemory<byte>> Sent { get; } = [];

        public ValueTask SendAsync(ReadOnlyMemory<byte> datagram, IPEndPoint target, CancellationToken ct = default)
        {
            Sent.Add(datagram);
            return ValueTask.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static V3SnmpChannel Channel(V3Agent agent, UsmUser user, UsmEngineCache? engines = null)
        => new(agent, RandomRequestIds.Shared, new CounterSaltSource(),
               engines ?? new UsmEngineCache(), Target(user));

    private static async Task<List<SnmpVariableSample>> DrainAsync(IAsyncEnumerable<SnmpVariableSample> s)
    {
        var got = new List<SnmpVariableSample>();
        await foreach (SnmpVariableSample x in s) got.Add(x);
        return got;
    }

    // ── the exchange ───────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_v3_read_discovers_the_engine_then_authenticates_and_decrypts()
    {
        UsmUser user = AuthPriv();
        var agent = new V3Agent(user);
        await using V3SnmpChannel channel = Channel(agent, user);

        List<SnmpVariableSample> got = await DrainAsync(channel.GetAsync(["1.3.6.1.2.1.1.5.0"]));

        Assert.Equal(1, agent.Discoveries);
        Assert.Equal("v3:1.3.6.1.2.1.1.5.0", Assert.Single(got).Value.As<string>());
        Assert.Equal("core-1", got[0].Target);
    }

    /// <summary>Discovery is a round trip, so it happens once and is then cached per (endpoint, user).</summary>
    [Fact]
    public async Task The_engine_is_discovered_once_and_reused()
    {
        UsmUser user = AuthPriv();
        var agent = new V3Agent(user);
        var engines = new UsmEngineCache();

        await using (V3SnmpChannel first = Channel(agent, user, engines))
            await DrainAsync(first.GetAsync(["1.3.6.1.2.1.1.5.0"]));

        await using (V3SnmpChannel second = Channel(agent, user, engines))
            await DrainAsync(second.GetAsync(["1.3.6.1.2.1.1.1.0"]));

        Assert.Equal(1, agent.Discoveries);
        Assert.Equal(2, agent.Requests);
    }

    /// <summary>
    /// RFC 3414 §3.2 step 7: an agent that considers us out of its time window says so with an
    /// authenticated Report, and the manager adopts its clock and retries — once.
    /// </summary>
    [Fact]
    public async Task A_time_sync_report_is_adopted_and_the_request_retried()
    {
        UsmUser user = AuthPriv();
        var agent = new V3Agent(user) { DemandResync = true };
        await using V3SnmpChannel channel = Channel(agent, user);

        List<SnmpVariableSample> got = await DrainAsync(channel.GetAsync(["1.3.6.1.2.1.1.5.0"]));

        Assert.Single(got);
        Assert.Equal(2, agent.Requests);              // the refused one, then the retry
    }

    [Fact]
    public async Task An_auth_no_priv_user_authenticates_without_encrypting()
    {
        UsmUser user = UsmUsers.Define("operator", u => u.WithAuth(AuthProtocol.HmacSha1, "auth-pass-1234"));
        var agent = new V3Agent(user);
        await using V3SnmpChannel channel = Channel(agent, user);

        Assert.Single(await DrainAsync(channel.GetAsync(["1.3.6.1.2.1.1.5.0"])));
    }

    /// <summary>
    /// RFC 7860's usmHMAC128SHA224AuthProtocol, which .NET has no SHA-224 for, authenticates end to end: keys localized
    /// with SHA-224, a 16-octet MAC, and AES on top.
    /// </summary>
    [Fact]
    public async Task A_sha_224_user_reads()
    {
        UsmUser user = UsmUsers.Define("operator", u => u.WithAuth(AuthProtocol.HmacSha224, "auth-pass-1234").WithPriv(PrivProtocol.Aes128, "priv-pass-1234"));
        var agent = new V3Agent(user);
        await using V3SnmpChannel channel = Channel(agent, user);

        Assert.Single(await DrainAsync(channel.GetAsync(["1.3.6.1.2.1.1.5.0"])));
        Assert.Equal(28, UsmCrypto.KeyLength(AuthProtocol.HmacSha224));
        Assert.True(UsmCrypto.IsSupported(AuthProtocol.HmacSha224));
    }

    /// <summary>A walk over v3 is GETBULK in a loop (RFC 3416 §4.2.3), and it still yields as it goes.</summary>
    [Fact]
    public async Task A_v3_walk_streams()
    {
        UsmUser user = AuthPriv();
        var agent = new V3Agent(user);
        await using V3SnmpChannel channel = Channel(agent, user);

        await foreach (SnmpVariableSample first in channel.WalkAsync("1.3.6.1.2.1.1"))
        {
            Assert.StartsWith("1.3.6.1.2.1.1.", first.Object.Name, StringComparison.Ordinal);
            return;                                   // stopped after one, so nothing materialised
        }

        Assert.Fail("the v3 walk yielded nothing");
    }

    /// <summary>A v3 walk asks each step for the target's max-repetitions, as the v1/v2c channel does.</summary>
    [Fact]
    public async Task A_v3_walk_asks_for_the_target_s_max_repetitions()
    {
        UsmUser user = AuthPriv();
        var agent = new V3Agent(user);
        await using var channel = new V3SnmpChannel(agent, RandomRequestIds.Shared, new CounterSaltSource(), new UsmEngineCache(), Target(user) with { MaxRepetitions = 4 });

        CancellationToken stop = TestContext.Current.CancellationToken;
        List<SnmpVariableSample> rows = await channel.WalkAsync("1.3.6.1.2.1.1", stop).Take(6).ToListAsync(stop);

        Assert.Equal(6, rows.Count);
        Assert.Equal([4, 4], agent.Repetitions);
    }

    /// <summary>A credential that cannot work fails where the target was written, not at the first read.</summary>
    [Fact]
    public void A_v3_target_without_a_user_is_refused_at_composition()
    {
        var agent = new V3Agent(AuthPriv());

        Assert.Throws<ArgumentException>(() => new V3SnmpChannel(
            agent, RandomRequestIds.Shared, new CounterSaltSource(), new UsmEngineCache(),
            new SnmpTarget { Name = "core-1", EndPoint = Agent, Version = SnmpVersion.V3 }));
    }

    /// <summary>
    /// <b>M5, bounded.</b> The recovery from an engine whose clock went backwards is one fresh discovery per
    /// exchange: an engine that answers every request with a time-sync Report — however it got that way — ends
    /// the read with an error after that one recovery, never in a loop of discoveries.
    /// </summary>
    [Fact]
    public async Task An_engine_whose_clock_went_backwards_and_never_agrees_is_rediscovered_once_then_refused()
    {
        UsmUser user = AuthPriv();
        var agent = new V3Agent(user) { DemandResync = true };
        var engines = new UsmEngineCache();
        await using V3SnmpChannel channel = Channel(agent, user, engines);
        await DrainAsync(channel.GetAsync(["1.3.6.1.2.1.1.5.0"]));          // synchronised at boots 7

        agent.Boots = 3;                                                     // restarted, boots not kept
        agent.AlwaysResync = true;

        await Assert.ThrowsAnyAsync<SnmpException>(async () => await DrainAsync(channel.GetAsync(["1.3.6.1.2.1.1.5.0"])));
        Assert.Equal(2, agent.Discoveries);                                  // the first, and exactly one more
    }

    // ── a GET larger than one message ──────────────────────────────────────────────────────────────

    private static IReadOnlyList<SnmpObjectReference> Many(int count)
        => [.. Enumerable.Range(1, count).Select(i => new SnmpObjectReference(Oid.Parse($"1.3.6.1.4.1.99.{i}.0")))];

    /// <summary>
    /// <b>M4, at v3.</b> Three hundred objects are not one datagram: the GET is sent as PDUs that each fit
    /// RFC 3417's unfragmented 1472 bytes, and the answers come back as one GET would give them.
    /// </summary>
    [Fact]
    public async Task A_v3_get_larger_than_one_datagram_is_sent_as_pdus_that_each_fit()
    {
        UsmUser user = AuthPriv();
        var agent = new V3Agent(user);
        await using V3SnmpChannel channel = Channel(agent, user);

        List<SnmpVariableSample> got = await DrainAsync(channel.GetAsync(Many(300)));

        Assert.Equal(Many(300).Select(o => o.Oid), got.Select(s => s.Object.Oid));      // every one, in order
        Assert.True(agent.RequestSizes.Count > 1, "three hundred objects are more than one datagram");
        Assert.All(agent.RequestSizes, size => Assert.True(size <= 1472, $"a {size}-byte request"));
    }

    /// <summary>
    /// An engine that says it takes less than 1472 bytes (its <c>msgMaxSize</c>, RFC 3412 §6.2) is sent no
    /// request larger than that: the engine named its limit, and the manager keeps to it.
    /// </summary>
    [Fact]
    public async Task A_v3_get_keeps_to_the_engines_own_msgMaxSize()
    {
        UsmUser user = AuthPriv();
        var agent = new V3Agent(user) { MaxSize = 700 };
        await using V3SnmpChannel channel = Channel(agent, user);

        List<SnmpVariableSample> got = await DrainAsync(channel.GetAsync(Many(100)));

        Assert.Equal(100, got.Count);
        Assert.All(agent.RequestSizes, size => Assert.True(size <= 700, $"a {size}-byte request"));
    }

    // ── composition ────────────────────────────────────────────────────────────────────────────────

    /// <summary>A v3 target declared in a file gets the USM envelope, with the user named once.</summary>
    [Fact]
    public async Task A_v3_target_from_configuration_gets_a_usm_channel()
    {
        ServiceProvider services = new ServiceCollection()
            .AddFathom(new ConfigurationBuilder().AddInMemoryCollection(
            [
                new("Fathom:Security:Users:0:Name", "operator"),
                new("Fathom:Security:Users:0:Auth", "HmacSha256"),
                new("Fathom:Security:Users:0:AuthPassword", "auth-pass-1234"),
                new("Fathom:Security:Users:0:Priv", "Aes128"),
                new("Fathom:Security:Users:0:PrivPassword", "priv-pass-1234"),
                new("Fathom:Environments:lab:Targets:core-1:Address", "10.0.0.1"),
                new("Fathom:Environments:lab:Targets:core-1:Version", "V3"),
                new("Fathom:Environments:lab:Targets:core-1:User", "operator"),
            ]).Build().GetSection("Fathom"))
            .BuildValidated();

        await using (services)
        {
            FathomEnvironments environment = services.GetRequiredService<FathomEnvironments>();
            SnmpTarget core1 = environment.Targets["core-1"].Target;

            Assert.Equal(SnmpVersion.V3, core1.Version);
            Assert.Equal("operator", core1.User?.UserName);
            Assert.Equal(AuthProtocol.HmacSha256, core1.User?.Auth);

            // The factory mints the USM channel for a v3 target and deserializes it with the MIB like any other;
            // the target it answers for is the v3 one, and the USM behaviour is pinned by the tests above.
            await using ISnmpChannel channel = services.GetRequiredService<ISnmpChannelFactory>().Create(core1);
            Assert.Equal(SnmpVersion.V3, channel.Target.Version);
            Assert.Equal("operator", channel.Target.User?.UserName);
        }
    }

    /// <summary>Naming a user nothing declares is a typo, and it says so rather than falling back.</summary>
    [Fact]
    public void A_target_naming_an_undeclared_user_is_an_error()
    {
        InvalidOperationException failed = Assert.Throws<InvalidOperationException>(() =>
            new ServiceCollection()
                .AddFathom(new ConfigurationBuilder().AddInMemoryCollection(
                [
                    new("Fathom:Environments:lab:Targets:core-1:Address", "10.0.0.1"),
                    new("Fathom:Environments:lab:Targets:core-1:Version", "V3"),
                    new("Fathom:Environments:lab:Targets:core-1:User", "nobody"),
                ]).Build().GetSection("Fathom"))
                .BuildValidated()
                .GetRequiredService<FathomEnvironments>());

        Assert.Contains("nobody", failed.Message, StringComparison.Ordinal);
    }

    private sealed class Unanswered : ISnmpExchange
    {
        public List<(int MessageId, int RequestId)> Attempts { get; } = [];

        public ValueTask<ReadOnlyMemory<byte>> ExchangeAsync(ReadOnlyMemory<byte> request, int requestId, IPEndPoint target,
            TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            V3Message message = V3Codec.Decode(request, static _ => null, out _, out _);
            Assert.Equal(message.MessageId, requestId);
            Attempts.Add((message.MessageId, message.ScopedPdu!.Pdu.RequestId));
            throw new SnmpUnreachableException(SnmpUnreachableReason.NoAnswer, target);
        }

        public ValueTask SendAsync(ReadOnlyMemory<byte> datagram, IPEndPoint target, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Trait("Regression", "Standards")]
    [Fact]
    public async Task A_v3_retransmission_should_have_a_fresh_message_idAsync()
    {
        await using var wire = new Unanswered();
        await using var engine = new SnmpEngine(wire);
        var target = new SnmpTarget
        {
            Name = "lab",
            EndPoint = new IPEndPoint(IPAddress.Loopback, 161),
            Version = SnmpVersion.V3,
            User = UsmUsers.Define("lab", static user => user.WithEngineId("80001F88046F7073")),
            Retries = 1,
        };
        await using ISnmpChannel channel = engine.CreateChannel(target);
        CancellationToken stop = TestContext.Current.CancellationToken;
        await Assert.ThrowsAsync<SnmpUnreachableException>(async () => await channel.GetAsync(["1.3.6.1.2.1.1.5.0"], stop).FirstAsync(stop));
        Assert.Equal(2, wire.Attempts.Count);
        Assert.Equal(wire.Attempts[0].RequestId, wire.Attempts[1].RequestId);
        Assert.NotEqual(wire.Attempts[0].MessageId, wire.Attempts[1].MessageId); // RFC 3412 section 6.2, SHOULD
    }

    [Trait("Regression", "Standards")]
    [Fact]
    public async Task A_v3_walk_retries_the_same_cursor_and_keeps_the_smaller_page()
    {
        UsmUser user = AuthPriv();
        var agent = new V3Agent(user) { BulkLimit = 2 };
        await using var channel = new V3SnmpChannel(agent, RandomRequestIds.Shared, new CounterSaltSource(), new UsmEngineCache(),
            Target(user) with { MaxRepetitions = 4 });
        CancellationToken stop = TestContext.Current.CancellationToken;

        List<SnmpVariableSample> rows = await channel.WalkAsync("1.3.6.1.2.1.1", stop).Take(3).ToListAsync(stop);

        Assert.Equal([4, 2, 2], agent.Repetitions);
        Assert.Equal(["1.3.6.1.2.1.1.1", "1.3.6.1.2.1.1.2", "1.3.6.1.2.1.1.2.1"], rows.Select(row => row.Object.Oid.ToString()));
    }

    [Trait("Regression", "Standards")]
    [Fact]
    public async Task A_v3_walk_surfaces_tooBig_at_one_repetition()
    {
        UsmUser user = AuthPriv();
        var agent = new V3Agent(user) { BulkLimit = 0 };
        await using var channel = new V3SnmpChannel(agent, RandomRequestIds.Shared, new CounterSaltSource(), new UsmEngineCache(),
            Target(user) with { MaxRepetitions = 2 });
        CancellationToken stop = TestContext.Current.CancellationToken;

        SnmpErrorException refusal = await Assert.ThrowsAsync<SnmpErrorException>(
            async () => await channel.WalkAsync("1.3.6.1.2.1.1", stop).FirstAsync(stop));

        Assert.Equal(SnmpErrorStatus.TooBig, refusal.ErrorStatus);
        Assert.Equal([2, 1], agent.Repetitions);
    }
}

/// <summary>
/// <b>Both ends of v3, talking to each other.</b> The client authenticates and encrypts, the engine verifies
/// and decrypts, and the agent between them never learns which version reached it — which is the proof that
/// USM is an envelope rather than a second agent.
/// </summary>
public sealed class V3ServerTests(ITestOutputHelper output) : IDisposable
{
    // What the exchange and the agent said, written to the test's output, which a failure shows. Three of these timed
    // out on loaded Windows runners, the last (15d71ce) after the port-collision fix, and a timeout alone does not say
    // whether the agent heard the request, refused it (1603), or answered a socket nobody read (1301, 1302, 1304).
    private readonly FakeLogCollector _said = new();

    private FakeLogger Log(string category) => new(_said, category);

    public void Dispose()
    {
        foreach (FakeLogRecord record in _said.GetSnapshot())
            output.WriteLine($"{record.Timestamp:HH:mm:ss.fff} {record.Category} {record.Level} [{record.Id.Id}]: {record.Message}"
                + (record.Exception is null ? "" : $" ({record.Exception.GetType().Name}: {record.Exception.Message})"));
    }

    private static readonly SnmpMib Mib = SnmpMib.Default;
    private static readonly byte[] EngineId = [0x80, 0x00, 0x1f, 0x88, 0x80, 0x0a, 0x0b, 0x0c, 0x0d];

    private static UsmUser Operator() => UsmUsers.Define("operator", u => u
        .WithAuth(AuthProtocol.HmacSha256, "auth-pass-1234")
        .WithPriv(PrivProtocol.Aes128, "priv-pass-1234"));

    private static SnmpVariableSet Served() => SnmpVariableSet.From(
    [
        new Varbind(Oid.Parse("1.3.6.1.2.1.1.1.0"), SnmpValue.OctetString("a v3 switch"u8.ToArray())),
        new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1"u8.ToArray())),
    ], Mib);

    private UdpSnmpListener Listen(UsmUser user) => new(
        new SnmpAgent(Served()),
        new IPEndPoint(IPAddress.Loopback, 0),
        new BerSnmpCodec(),
        logger: Log("agent"),
        usm: new UsmEngine(EngineId, [user]));

    [Fact]
    public async Task A_v3_client_reads_a_v3_agent_over_real_udp()
    {
        UsmUser user = Operator();
        await using UdpSnmpListener agent = Listen(user);
        await using var exchange = new UdpSnmpExchange(logger: Log("exchange"));

        await using var channel = new V3SnmpChannel(
            exchange, RandomRequestIds.Shared, new CounterSaltSource(), new UsmEngineCache(),
            new SnmpTarget
            {
                Name = "core-1",
                EndPoint = agent.EndPoint,
                Version = SnmpVersion.V3,
                User = user,
                Timeout = TimeSpan.FromSeconds(10),
            });

        SnmpVariableSet read = await channel.GetVariablesAsync([Mib.Reference("sysName.0")], Mib);

        Assert.Equal("core-1", read.Get<string>("sysName.0"));
    }

    /// <summary>
    /// <b>One credential the store cannot use does not cost the others theirs.</b> The engine derives a key from
    /// every user its store hands it, before it judges a datagram, so one file declaring a protocol and no
    /// passphrase once faulted that derivation — at start, and again on every datagram after a rotation — and
    /// no v3 user of the agent was answered. The store skips it, and the user beside it reads.
    /// </summary>
    [Fact]
    public async Task One_unusable_credential_in_a_directory_does_not_stop_the_agent_serving_the_rest()
    {
        string directory = Directory.CreateTempSubdirectory("fathom-usm-agent").FullName;
        try
        {
            UsmUser user = Operator();
            File.WriteAllText(Path.Combine(directory, "usm.operator"), UsmUserText.Format(user));
            File.WriteAllText(Path.Combine(directory, "usm.mallory"), "auth=HmacSha256\n");
            await using var agent = new UdpSnmpListener(
                new SnmpAgent(Served()),
                new IPEndPoint(IPAddress.Loopback, 0),
                usm: new UsmEngine(SnmpEngineIdentity.FromEngineId(EngineId), UsmUsers.FromDirectory(directory, "usm.")));
            await using var exchange = new UdpSnmpExchange(logger: Log("exchange"));
            await using var channel = new V3SnmpChannel(
                exchange, RandomRequestIds.Shared, new CounterSaltSource(), new UsmEngineCache(),
                new SnmpTarget
                {
                    Name = "core-1",
                    EndPoint = agent.EndPoint,
                    Version = SnmpVersion.V3,
                    User = user,
                    Timeout = TimeSpan.FromSeconds(10),
                });

            SnmpVariableSet read = await channel.GetVariablesAsync([Mib.Reference("sysName.0")], Mib);

            Assert.Equal("core-1", read.Get<string>("sysName.0"));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    /// <summary>A walk over v3 terminates against a real engine, not only against a double.</summary>
    [Fact]
    public async Task A_v3_walk_against_a_real_engine_terminates()
    {
        UsmUser user = Operator();
        await using UdpSnmpListener agent = Listen(user);
        await using var exchange = new UdpSnmpExchange(logger: Log("exchange"));

        await using var channel = new V3SnmpChannel(
            exchange, RandomRequestIds.Shared, new CounterSaltSource(), new UsmEngineCache(),
            new SnmpTarget
            {
                Name = "core-1",
                EndPoint = agent.EndPoint,
                Version = SnmpVersion.V3,
                User = user,
                Timeout = TimeSpan.FromSeconds(10),
            });

        var walked = new List<string>();
        await foreach (SnmpVariableSample sample in channel.WalkAsync(Mib.Reference("system")))
            walked.Add(Mib.Describe(sample.Object.Oid));

        Assert.Equal(["sysDescr.0", "sysName.0"], walked);
    }

    /// <summary>
    /// A wrong passphrase does not read. The engine answers a Report it cannot be talked out of, so the
    /// client gives up rather than retrying for ever.
    /// </summary>
    [Fact]
    public async Task A_wrong_passphrase_cannot_read()
    {
        await using UdpSnmpListener agent = Listen(Operator());
        await using var exchange = new UdpSnmpExchange(logger: Log("exchange"));

        UsmUser wrong = UsmUsers.Define("operator", u => u
            .WithAuth(AuthProtocol.HmacSha256, "the-wrong-passphrase")
            .WithPriv(PrivProtocol.Aes128, "priv-pass-1234"));

        await using var channel = new V3SnmpChannel(
            exchange, RandomRequestIds.Shared, new CounterSaltSource(), new UsmEngineCache(),
            new SnmpTarget
            {
                Name = "core-1",
                EndPoint = agent.EndPoint,
                Version = SnmpVersion.V3,
                User = wrong,
                Timeout = TimeSpan.FromSeconds(2),
            });

        await Assert.ThrowsAnyAsync<SnmpException>(
            async () => await channel.GetAsync([Mib.Reference("sysName.0")]).ToListAsync());
    }

    /// <summary>The same listener still answers v2c, because USM is an envelope and not a second agent.</summary>
    [Fact]
    public async Task One_listener_answers_both_versions()
    {
        await using UdpSnmpListener agent = Listen(Operator());
        await using var exchange = new UdpSnmpExchange(logger: Log("exchange"));

        await using var v2c = new SnmpChannel(
            new SnmpTarget { Name = "core-1", EndPoint = agent.EndPoint, Timeout = TimeSpan.FromSeconds(10) },
            exchange,
            new BerSnmpCodec());

        SnmpVariableSet read = await v2c.GetVariablesAsync([Mib.Reference("sysName.0")], Mib);

        Assert.Equal("core-1", read.Get<string>("sysName.0"));
    }

    /// <summary>
    /// <b>H1, at v3, over the wire.</b> An authPriv user the engine serves reads; its SET is refused with
    /// <c>authorizationError</c> and the served value stays, until the agent names it a write user.
    /// </summary>
    [Fact]
    public async Task A_v3_user_writes_only_when_the_agent_grants_it()
    {
        UsmUser user = Operator();
        SnmpVariableSet values = Served();
        await using var readOnly = new UdpSnmpListener(new SnmpAgent(values), new IPEndPoint(IPAddress.Loopback, 0), usm: new UsmEngine(EngineId, [user]));
        await using var writable = new UdpSnmpListener(new SnmpAgent(Served(), writeUsers: ["operator"]), new IPEndPoint(IPAddress.Loopback, 0), usm: new UsmEngine(EngineId, [user]));
        await using var exchange = new UdpSnmpExchange(logger: Log("exchange"));
        V3SnmpChannel To(IPEndPoint at) => new(exchange, RandomRequestIds.Shared, new CounterSaltSource(), new UsmEngineCache(),
            // The assertion is the agent's answer, not its speed: 5s was missed twice on a loaded Windows runner, so the budget is the 10s other exchange tests give a busy machine.
            new SnmpTarget { Name = "core-1", EndPoint = at, Version = SnmpVersion.V3, User = user, Timeout = TimeSpan.FromSeconds(10) });
        var renamed = new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("renamed"u8.ToArray()));

        await using V3SnmpChannel refusedChannel = To(readOnly.EndPoint);
        SnmpErrorException refused = await Assert.ThrowsAsync<SnmpErrorException>(
            async () => await refusedChannel.SetAsync([renamed]).ToListAsync());
        await using V3SnmpChannel grantedChannel = To(writable.EndPoint);
        await grantedChannel.SetAsync([renamed]).ToListAsync();

        Assert.Equal(SnmpErrorStatus.AuthorizationError, refused.ErrorStatus);
        Assert.Equal("core-1", (await refusedChannel.GetVariablesAsync([Mib.Reference("sysName.0")], Mib)).Get<string>("sysName.0"));
        Assert.Equal("renamed", (await grantedChannel.GetVariablesAsync([Mib.Reference("sysName.0")], Mib)).Get<string>("sysName.0"));
    }
}
