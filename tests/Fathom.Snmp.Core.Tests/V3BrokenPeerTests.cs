// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Net.Sockets;
using Fathom.Snmp;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>An authoritative engine that is broken, or is not the engine at all.</b> <see cref="V3HostilePeerTests"/>
/// holds the peer that signs a lie; these are the replies around it: bytes that are not a message, a Report
/// this manager cannot act on, a discovery answered with something that is not one, an answer whose error
/// status hides a downgrade, a forged datagram that arrives before the real one — and what one caller's
/// failure may cost the next.
/// </summary>
public sealed class V3BrokenPeerTests
{
    private static readonly IPEndPoint Agent = new(IPAddress.Loopback, 161);
    private static readonly byte[] EngineId = [0x80, 0x00, 0x1f, 0x88, 0x80, 0x01, 0x02, 0x03, 0x04];
    private static readonly byte[] OtherEngineId = [0x80, 0x00, 0x1f, 0x88, 0x80, 0x0a, 0x0b, 0x0c, 0x0d];
    private static readonly Oid SysName = Oid.Parse("1.3.6.1.2.1.1.5.0");

    private static SnmpTarget Target(UsmUser user, IPEndPoint? at = null) => new()
    {
        Name = "core-1",
        EndPoint = at ?? Agent,
        Version = SnmpVersion.V3,
        User = user,
        // The budget a busy machine cannot miss, as every served-v3 test has: the engine-discovery probe missed 5s
        // twice under a loaded Windows run, and passed 25 of 25 alone.
        Timeout = TimeSpan.FromSeconds(10),
    };

    private static UsmUser AuthPriv() => UsmUsers.Define("operator", u => u
        .WithAuth(AuthProtocol.HmacSha256, "auth-pass-1234")
        .WithPriv(PrivProtocol.Aes128, "priv-pass-1234"));

    private static UsmUser AuthNoPriv() => UsmUsers.Define("operator", u => u.WithAuth(AuthProtocol.HmacSha256, "auth-pass-1234"));

    /// <summary>
    /// An authoritative engine a test scripts: it answers discovery and requests honestly unless told how to
    /// answer instead, and remembers what it was asked.
    /// </summary>
    private sealed class Engine(UsmUser user) : ISnmpExchange
    {
        public int Boots { get; set; } = 7;
        public int Time { get; set; } = 1234;
        public int Discoveries { get; private set; }
        public List<V3Message> Asked { get; } = [];

        /// <summary>How discovery is answered; honestly when <see langword="null"/>.</summary>
        public Func<Engine, V3Message, ReadOnlyMemory<byte>>? Discovery { get; set; }

        /// <summary>How a request is answered; honestly when <see langword="null"/>.</summary>
        public Func<Engine, V3Message, ReadOnlyMemory<byte>>? Answer { get; set; }

        /// <summary>What discovery waits for before it is answered: nothing, unless a test holds it.</summary>
        public Task Until { get; set; } = Task.CompletedTask;

        public async ValueTask<ReadOnlyMemory<byte>> ExchangeAsync(
            ReadOnlyMemory<byte> request, int requestId, IPEndPoint target, TimeSpan timeout, CancellationToken ct)
        {
            V3Message message = V3Codec.Decode(request, _ => Credentials(user.Priv), out _, out _);
            if (message.Security.EngineId.Length == 0)
            {
                Discoveries++;
                await Until.WaitAsync(ct);
                return Discovery?.Invoke(this, message) ?? Report(message, UsmStats.UnknownEngineIds, signed: false);
            }

            Asked.Add(message);
            return Answer?.Invoke(this, message) ?? Respond(message);
        }

        /// <summary>The honest answer, or one shaped by the caller: another PDU, another engine, a weaker level.</summary>
        public byte[] Respond(V3Message request, Func<Pdu, Pdu>? shape = null, byte[]? engineId = null, int? boots = null, bool clear = false, byte[]? contextEngineId = null)
        {
            Pdu asked = request.ScopedPdu!.Pdu;
            Pdu honest = asked with
            {
                Type = PduType.Response,
                ErrorStatus = 0,
                ErrorIndex = 0,
                Varbinds = [.. asked.Varbinds.Select(v => new Varbind(v.Oid, v.Value.Type == SmiType.Null ? SnmpValue.OctetString("a value"u8.ToArray()) : v.Value))],
            };
            return Encode(
                request,
                new ScopedPdu { ContextEngineId = contextEngineId ?? request.ScopedPdu.ContextEngineId, ContextName = request.ScopedPdu.ContextName, Pdu = shape?.Invoke(honest) ?? honest },
                Credentials(clear ? PrivProtocol.None : user.Priv),
                clear ? SnmpSecurityLevel.AuthNoPriv : request.SecurityLevel,
                engineId,
                boots);
        }

        /// <summary>A Report naming <paramref name="counter"/>: signed as the request was, or unsigned as discovery's is.</summary>
        public byte[] Report(V3Message request, Oid counter, bool signed, byte[]? engineId = null, PduType type = PduType.Report)
            => Encode(
                request,
                new ScopedPdu
                {
                    ContextEngineId = engineId ?? EngineId,
                    Pdu = new Pdu { Type = type, RequestId = request.ScopedPdu?.Pdu.RequestId ?? 0, Varbinds = [new Varbind(counter, SnmpValue.Counter32(1))] },
                },
                signed ? Credentials(PrivProtocol.None) : new UsmCredentials { UserName = string.Empty },
                signed ? SnmpSecurityLevel.AuthNoPriv : SnmpSecurityLevel.NoAuthNoPriv,
                engineId,
                null);

        private byte[] Encode(V3Message request, ScopedPdu payload, UsmCredentials credentials, SnmpSecurityLevel level, byte[]? engineId, int? boots)
            => V3Codec.Encode(
                new V3Message
                {
                    MessageId = request.MessageId,
                    SecurityLevel = level,
                    Security = new UsmSecurityParameters { EngineId = engineId ?? EngineId, EngineBoots = boots ?? Boots, EngineTime = Time, UserName = credentials.UserName },
                    ScopedPdu = payload,
                },
                credentials,
                stackalloc byte[8]);

        public UsmCredentials Credentials(PrivProtocol priv) => new()
        {
            UserName = user.UserName,
            Auth = user.Auth,
            Priv = user.Priv is PrivProtocol.None ? PrivProtocol.None : priv,
            AuthKey = user.Auth is AuthProtocol.None ? Array.Empty<byte>() : UsmCrypto.PasswordToKey(user.Auth, user.AuthPassword, EngineId),
            PrivKey = priv is PrivProtocol.None || user.Priv is PrivProtocol.None ? Array.Empty<byte>() : UsmCrypto.DerivePrivKey(user.Auth, priv, user.PrivPassword, EngineId),
        };

        public ValueTask SendAsync(ReadOnlyMemory<byte> datagram, IPEndPoint target, CancellationToken ct = default) => ValueTask.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static V3SnmpChannel Channel(ISnmpExchange exchange, UsmUser user, UsmEngineCache? engines = null, IPEndPoint? at = null, ILogger? logger = null)
        => new(exchange, RandomRequestIds.Shared, new CounterSaltSource(), engines ?? new UsmEngineCache(), Target(user, at), logger);

    private static async Task<List<SnmpVariableSample>> ReadAsync(V3SnmpChannel channel, CancellationToken cancellationToken = default)
        => await channel.GetAsync([new SnmpObjectReference("sysName.0", SysName)], cancellationToken).ToListAsync(cancellationToken);

    // ── bytes that are not a message ───────────────────────────────────────────────────────────────

    /// <summary>
    /// A reply that cannot be decoded is the peer's failure, in the family: the decoder's <c>BerException</c>
    /// and the header's <c>FormatException</c> both leave as <see cref="SnmpProtocolException"/>, naming the
    /// target and keeping the decoder's word inside.
    /// </summary>
    [Fact]
    public async Task A_reply_that_is_not_a_message_is_a_protocol_failure_naming_the_target()
    {
        UsmUser user = AuthPriv();
        await using V3SnmpChannel channel = Channel(new Engine(user) { Answer = (_, _) => new byte[] { 0x30, 0x03, 0x02, 0x01 } }, user);

        SnmpProtocolException refused = await Assert.ThrowsAsync<SnmpProtocolException>(() => ReadAsync(channel));

        Assert.IsType<Fathom.Asn.BerException>(refused.InnerException);
        Assert.Contains(Agent.ToString(), refused.Message, StringComparison.Ordinal);
    }

    /// <summary>The header's own refusals — a security model that is not USM here — are the same failure.</summary>
    [Fact]
    public async Task A_reply_whose_header_is_refused_is_a_protocol_failure()
    {
        UsmUser user = AuthPriv();
        await using V3SnmpChannel channel = Channel(new Engine(user) { Answer = (engine, request) => NotUsm(engine.Respond(request)) }, user);

        SnmpProtocolException refused = await Assert.ThrowsAsync<SnmpProtocolException>(() => ReadAsync(channel));

        Assert.IsType<FormatException>(refused.InnerException);
    }

    // msgGlobalData ends "OCTET STRING msgFlags (1) = auth|priv|reportable, INTEGER msgSecurityModel (1) = 3": the
    // model, rewritten to one that is not USM.
    private static byte[] NotUsm(byte[] message)
    {
        int flags = message.AsSpan().IndexOf<byte>([0x04, 0x01, 0x07, 0x02, 0x01, 0x03]);
        Assert.True(flags > 0, "the reply's msgGlobalData was not where an authPriv message has it");
        message[flags + 5] = 0x09;
        return message;
    }

    // ── discovery ──────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// RFC 3414 §4: discovery is answered with a Report carrying the engine's snmpEngineID, which RFC 3411 §5
    /// makes 5 to 32 octets. Anything else — a Response, a Report naming no engine, bytes that are not a
    /// message — teaches nothing, and keys localized to it would be keys to nobody.
    /// </summary>
    [Theory]
    [InlineData("a response")]
    [InlineData("no engine id")]
    [InlineData("not a message")]
    public async Task A_discovery_that_is_not_answered_with_a_report_naming_an_engine_is_refused(string answered)
    {
        UsmUser user = AuthPriv();
        var engine = new Engine(user)
        {
            Discovery = (self, probe) => answered switch
            {
                "a response" => self.Report(probe, UsmStats.UnknownEngineIds, signed: false, type: PduType.Response),
                "no engine id" => self.Report(probe, UsmStats.UnknownEngineIds, signed: false, engineId: []),
                _ => new byte[] { 0x30, 0x03, 0x02, 0x01 },
            },
        };
        await using V3SnmpChannel channel = Channel(engine, user);

        await Assert.ThrowsAsync<SnmpProtocolException>(() => ReadAsync(channel));

        Assert.Empty(engine.Asked);                                         // nothing was signed for an engine nobody learned
    }

    /// <summary>
    /// <b>A discovery that failed is not the next caller's answer.</b> The probe is shared, so every caller
    /// waiting on it gets its failure; the one who asks afterwards probes again.
    /// </summary>
    [Fact]
    public async Task A_discovery_that_failed_is_asked_again_by_the_next_caller()
    {
        UsmUser user = AuthPriv();
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var engine = new Engine(user) { Until = held.Task, Discovery = (_, _) => new byte[] { 0x30, 0x03, 0x02, 0x01 } };
        var engines = new UsmEngineCache();
        await using V3SnmpChannel channel = Channel(engine, user, engines);

        Task<List<SnmpVariableSample>> first = ReadAsync(channel);
        held.SetResult();
        await Assert.ThrowsAsync<SnmpProtocolException>(() => first);
        engine.Discovery = null;                                             // the engine answers properly now
        engine.Until = Task.CompletedTask;

        List<SnmpVariableSample> read = await ReadAsync(channel);

        Assert.Single(read);
        Assert.Equal(2, engine.Discoveries);
    }

    /// <summary>
    /// <b>One caller's cancellation is its own.</b> The probe belongs to everyone waiting on that engine, so a
    /// caller that stops waiting takes only its wait with it; the others get the engine the probe finds.
    /// </summary>
    [Fact]
    public async Task One_callers_cancellation_does_not_fail_the_others_waiting_on_the_same_discovery()
    {
        UsmUser user = AuthPriv();
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var engine = new Engine(user) { Until = held.Task };
        var engines = new UsmEngineCache();
        await using V3SnmpChannel impatient = Channel(engine, user, engines);
        await using V3SnmpChannel patient = Channel(engine, user, engines);
        using var leaving = new CancellationTokenSource();

        Task<List<SnmpVariableSample>> first = ReadAsync(impatient, leaving.Token);
        Assert.True(await Eventually.TrueAsync(() => engine.Discoveries == 1), "the probe never left");
        Task<List<SnmpVariableSample>> second = ReadAsync(patient);
        await leaving.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        held.SetResult();

        Assert.Single(await second);
        Assert.Equal(1, engine.Discoveries);
    }

    // ── a Report this manager cannot act on ────────────────────────────────────────────────────────

    /// <summary>
    /// A Report outside the usmStats counters says why the engine refused, and that reason is the failure: the
    /// counter by its RFC name when it has one (RFC 3412's snmpMPDStats, RFC 3413's context counters), by its
    /// OID otherwise. Raised as genErr at index 0, it was an error status no agent had sent.
    /// </summary>
    [Theory]
    [InlineData("1.3.6.1.6.3.12.1.5.0", "snmpUnknownContexts")]
    [InlineData("1.3.6.1.6.3.11.2.1.3.0", "snmpUnknownPDUHandlers")]
    [InlineData("1.3.6.1.4.1.99.1.0", "1.3.6.1.4.1.99.1.0")]
    public async Task A_report_outside_the_usm_counters_is_raised_naming_its_counter(string counter, string named)
    {
        UsmUser user = AuthNoPriv();
        // The clock the engine reports is the one a manager starts from, so the Report is timely as it stands.
        var engine = new Engine(user) { Boots = 0, Time = 0, Answer = (self, request) => self.Report(request, Oid.Parse(counter), signed: true) };
        await using V3SnmpChannel channel = Channel(engine, user);

        SnmpAuthenticationException refused = await Assert.ThrowsAsync<SnmpAuthenticationException>(() => ReadAsync(channel));

        Assert.Contains(named, refused.Message, StringComparison.Ordinal);
        Assert.Contains(Agent.ToString(), refused.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A credential Report says what to change, not only which counter moved: a wrong passphrase is a passphrase,
    /// an unknown user is a user the agent lacks. An operator read <c>usmStatsWrongDigests ... the engine refused
    /// user</c> and had to know RFC 3414 to learn it was the authentication passphrase.
    /// </summary>
    [Theory]
    [InlineData("1.3.6.1.6.3.15.1.1.3.0", "has no user")]
    [InlineData("1.3.6.1.6.3.15.1.1.5.0", "authentication passphrase or protocol")]
    [InlineData("1.3.6.1.6.3.15.1.1.6.0", "privacy passphrase or protocol")]
    [InlineData("1.3.6.1.6.3.15.1.1.1.0", "at AuthNoPriv")]
    public async Task A_credential_report_says_what_to_change(string counter, string why)
    {
        UsmUser user = AuthNoPriv();
        var engine = new Engine(user) { Boots = 0, Time = 0, Answer = (self, request) => self.Report(request, Oid.Parse(counter), signed: false) };
        await using V3SnmpChannel channel = Channel(engine, user);

        SnmpAuthenticationException refused = await Assert.ThrowsAsync<SnmpAuthenticationException>(() => ReadAsync(channel));

        Assert.Contains(why, refused.Message, StringComparison.Ordinal);
    }

    /// <summary>A time-window Report is honoured once; a second names its counter rather than an error status nobody sent.</summary>
    [Fact]
    public async Task A_second_time_window_report_is_raised_naming_its_counter()
    {
        UsmUser user = AuthNoPriv();
        var engine = new Engine(user) { Answer = (self, request) => self.Report(request, UsmStats.NotInTimeWindows, signed: true) };
        await using V3SnmpChannel channel = Channel(engine, user);

        SnmpAuthenticationException refused = await Assert.ThrowsAsync<SnmpAuthenticationException>(() => ReadAsync(channel));

        Assert.Contains("usmStatsNotInTimeWindows", refused.Message, StringComparison.Ordinal);
        Assert.Equal(2, engine.Asked.Count);                                // the ask, and the one retry the Report earns
    }

    // ── what a reply must match, checked before anything is believed ──────────────────────────────

    /// <summary>
    /// <b>A clock is adopted only from the engine that was asked.</b> RFC 3412 §7.2 step 12b discards a reply
    /// naming another authoritative engine; adopted first, that stranger's boots and time became the cached
    /// clock of the real one, and every genuine reply after it read as a replay.
    /// </summary>
    [Fact]
    public async Task A_reply_naming_another_engine_does_not_move_the_clock_of_the_one_asked()
    {
        UsmUser user = AuthNoPriv();
        var engine = new Engine(user);
        var engines = new UsmEngineCache();
        await using V3SnmpChannel channel = Channel(engine, user, engines);
        await ReadAsync(channel);                                           // synchronised at boots 7
        engine.Answer = (self, request) => self.Respond(request, engineId: OtherEngineId, boots: 9000);

        await Assert.ThrowsAsync<SnmpProtocolException>(() => ReadAsync(channel));

        EngineEntry cached = await engines.GetOrDiscoverAsync(Agent, user, () => throw new InvalidOperationException("the engine was forgotten"), CancellationToken.None);
        Assert.Equal(7, cached.Boots);
    }

    /// <summary>
    /// <b>An error status does not excuse the checks.</b> A SET sent authPriv and refused in the clear is the
    /// same downgrade as one answered in the clear: the refusal, and what it says about the write, crossed the
    /// network readable. RFC 3412 §7.2 step 12b is about the message, whatever its PDU reports.
    /// </summary>
    [Fact]
    public async Task An_encrypted_set_refused_in_cleartext_is_a_downgrade_not_an_error_status()
    {
        UsmUser user = AuthPriv();
        var engine = new Engine(user) { Answer = (self, request) => self.Respond(request, pdu => pdu with { Status = SnmpErrorStatus.NoAccess, ErrorIndex = 1 }, clear: true) };
        await using V3SnmpChannel channel = Channel(engine, user);

        SnmpAuthenticationException refused = await Assert.ThrowsAsync<SnmpAuthenticationException>(
            async () => await channel.SetAsync([new Varbind(SysName, SnmpValue.OctetString("edge-9"u8.ToArray()))]).ToListAsync());

        Assert.Contains("privacy", refused.Message, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>And an honest refusal is still the agent's answer: the checks pass, and the error status is raised.</summary>
    [Fact]
    public async Task An_error_status_from_an_honest_engine_is_still_raised_as_one()
    {
        UsmUser user = AuthPriv();
        var engine = new Engine(user) { Answer = (self, request) => self.Respond(request, pdu => pdu with { Status = SnmpErrorStatus.NoAccess, ErrorIndex = 1 }) };
        await using V3SnmpChannel channel = Channel(engine, user);

        SnmpErrorException refused = await Assert.ThrowsAsync<SnmpErrorException>(
            async () => await channel.SetAsync([new Varbind(SysName, SnmpValue.OctetString("edge-9"u8.ToArray()))]).ToListAsync());

        Assert.Equal(SnmpErrorStatus.NoAccess, refused.ErrorStatus);
    }

    /// <summary>
    /// RFC 3416 §4.2.1 at v3: the answer to a request is a Response. A request reflected back by something
    /// holding no key corresponds perfectly for a noAuth user, and its values are the NULLs it was sent with.
    /// </summary>
    [Fact]
    public async Task A_request_reflected_back_is_refused_rather_than_read_as_null_values()
    {
        UsmUser user = UsmUsers.Define("guest", _ => { });
        var engine = new Engine(user) { Answer = (self, request) => self.Respond(request, _ => request.ScopedPdu!.Pdu) };
        await using V3SnmpChannel channel = Channel(engine, user);

        SnmpProtocolException refused = await Assert.ThrowsAsync<SnmpProtocolException>(() => ReadAsync(channel));

        Assert.Contains(nameof(PduType.Response), refused.Message, StringComparison.Ordinal);
    }

    // ── an id somebody else drew ──────────────────────────────────────────────────────────────────

    /// <summary>The engine behind an exchange that already has the first message id it is offered in flight, once for discovery and once for the request.</summary>
    private sealed class Occupied(Engine engine) : ISnmpExchange
    {
        private bool _probeRefused, _requestRefused;

        public int Refused { get; private set; }

        public ValueTask<ReadOnlyMemory<byte>> ExchangeAsync(
            ReadOnlyMemory<byte> request, int requestId, IPEndPoint target, TimeSpan timeout, CancellationToken ct)
        {
            bool probe = V3Codec.Decode(request, _ => null, out _, out _).Security.EngineId.Length == 0;
            ref bool refused = ref (probe ? ref _probeRefused : ref _requestRefused);
            if (refused) return engine.ExchangeAsync(request, requestId, target, timeout, ct);
            refused = true;
            Refused++;
            throw new SnmpRequestIdInUseException(requestId, target);
        }

        public ValueTask SendAsync(ReadOnlyMemory<byte> datagram, IPEndPoint target, CancellationToken ct = default) => ValueTask.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>A message id already in flight to the engine is drawn again, for the discovery probe and for the request alike.</summary>
    [Fact]
    public async Task A_message_id_already_in_flight_to_the_engine_is_drawn_again()
    {
        UsmUser user = AuthPriv();
        var exchange = new Occupied(new Engine(user));
        await using V3SnmpChannel channel = Channel(exchange, user);

        Assert.Single(await ReadAsync(channel));
        Assert.Equal(2, exchange.Refused);
    }

    // ── a walk the engine cuts short ──────────────────────────────────────────────────────────────

    /// <summary>A v3 walk whose OIDs stop increasing ends as the v1/v2c walk does: the rows read, then a protocol failure.</summary>
    [Fact]
    public async Task A_walk_whose_oids_do_not_increase_ends_as_a_protocol_failure_after_the_rows_read()
    {
        UsmUser user = AuthPriv();
        Oid stuck = Oid.Parse("1.3.6.1.2.1.1.1.0");
        var engine = new Engine(user) { Answer = (self, request) => self.Respond(request, pdu => pdu with { Varbinds = [new Varbind(stuck, SnmpValue.OctetString("same again"u8.ToArray()))] }) };
        await using V3SnmpChannel channel = Channel(engine, user);
        var read = new List<SnmpVariableSample>();

        await Assert.ThrowsAsync<SnmpProtocolException>(async () =>
        {
            await foreach (SnmpVariableSample sample in channel.WalkAsync(new SnmpObjectReference("system", Oid.Parse("1.3.6.1.2.1.1")))) read.Add(sample);
        });

        Assert.Single(read);
        Assert.Equal(2, engine.Asked.Count);
    }

    // ── a forged datagram that arrives first ──────────────────────────────────────────────────────

    /// <summary>
    /// A UDP agent that answers each datagram with what a scripted engine says, sending first whatever a test
    /// makes of the genuine answer — the datagrams of someone who saw the request.
    /// </summary>
    private sealed class OnTheWire : IDisposable
    {
        private readonly Socket _socket = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        private readonly CancellationTokenSource _stop = new();

        public OnTheWire(Engine engine, Func<V3Message, byte[], IEnumerable<byte[]>> before)
        {
            _socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            EndPoint = (IPEndPoint)_socket.LocalEndPoint!;
            _ = Task.Run(async () =>
            {
                var buffer = new byte[65535];
                while (!_stop.IsCancellationRequested)
                {
                    SocketReceiveFromResult from;
                    try { from = await _socket.ReceiveFromAsync(buffer, new IPEndPoint(IPAddress.Any, 0), _stop.Token); }
                    catch (OperationCanceledException) { return; }
                    catch (SocketException) { return; }

                    byte[] request = buffer.AsSpan(0, from.ReceivedBytes).ToArray();
                    V3Message asked = V3Codec.Decode(request, _ => engine.Credentials(PrivProtocol.Aes128), out _, out _);
                    byte[] genuine = (await engine.ExchangeAsync(request, 0, EndPoint, TimeSpan.Zero, _stop.Token)).ToArray();
                    foreach (byte[] forged in asked.Security.EngineId.Length == 0 ? [] : before(asked, genuine))
                        await _socket.SendToAsync(forged, from.RemoteEndPoint, _stop.Token);
                    await _socket.SendToAsync(genuine, from.RemoteEndPoint, _stop.Token);
                }
            });
        }

        public IPEndPoint EndPoint { get; }

        public void Dispose() { _stop.Cancel(); _socket.Dispose(); _stop.Dispose(); }
    }

    /// <summary>
    /// <b>A reply that does not authenticate is discarded, and the request stays outstanding.</b> The msgID
    /// travels in the clear, so whoever can see a request and write its source address can answer it first.
    /// RFC 3414 §3.2 step 6 discards a message whose digest is wrong — it does not end the exchange with it —
    /// so the genuine reply behind the forgery is the one that is read, inside the same timeout. Each discard
    /// is said (<b>1051</b>), because a forgery on the path is something an operator wants to know of.
    /// </summary>
    [Fact]
    public async Task A_forged_reply_that_does_not_authenticate_is_discarded_and_the_genuine_one_is_read()
    {
        UsmUser user = AuthPriv();
        using var wire = new OnTheWire(new Engine(user), (_, genuine) =>
        {
            byte[] forged = [.. genuine];
            forged[^1] ^= 0xFF;                                             // the same msgID, a payload the MAC does not cover
            return [forged, forged];
        });
        var provider = new FakeLoggerProvider();
        await using var exchange = new UdpSnmpExchange();
        await using V3SnmpChannel channel = Channel(exchange, user, at: wire.EndPoint, logger: new LoggerFactory([provider]).CreateLogger("Fathom.Wire"));

        List<SnmpVariableSample> read = await ReadAsync(channel);

        Assert.Equal("a value", Assert.Single(read).Value.As<string>());
        Assert.Equal(0, exchange.Pending);
        Assert.Equal(2, provider.Collector.GetSnapshot().Count(r => r.Id.Id == 1051));
    }

    /// <summary>The same through the exchange a target's retransmit and breaker words wrap: the judging reaches the socket.</summary>
    [Fact]
    public async Task A_forged_reply_is_discarded_beneath_the_resilient_exchange_too()
    {
        UsmUser user = AuthPriv();
        using var wire = new OnTheWire(new Engine(user), (_, genuine) =>
        {
            byte[] forged = [.. genuine];
            forged[^1] ^= 0xFF;
            return [forged];
        });
        await using var udp = new UdpSnmpExchange();
        SnmpTarget target = Target(user, wire.EndPoint) with { Retries = 1 };
        var resilient = new ResilientSnmpExchange(udp, FathomResilience.For(new Polly.ResiliencePipelineBuilder(), target));
        await using var channel = new V3SnmpChannel(resilient, RandomRequestIds.Shared, new CounterSaltSource(), new UsmEngineCache(), target);

        Assert.Single(await ReadAsync(channel));
    }

    // ── an inform's context is its sender's ───────────────────────────────────────────────────────

    /// <summary>
    /// <b>An inform names the engine that sends it as its context</b> (RFC 3413 §3.3: the contextEngineID of a
    /// notification is where the management information is, which is the originator), though the receiver is
    /// the authoritative engine of the message. The acknowledgement echoes that context (RFC 3412 §7.1), and
    /// the echo is checked against what was sent.
    /// </summary>
    [Fact]
    public async Task An_inform_names_its_senders_engine_as_the_context_and_its_acknowledgement_echoes_it()
    {
        UsmUser user = AuthNoPriv();
        byte[] senders = Convert.FromHexString("80001F8880597CD91E858F036B");
        var receiver = new Engine(user);
        var sender = new V3SnmpNotificationSender(receiver, RandomRequestIds.Shared, new CounterSaltSource(), new SnmpEngineIdentity(senders, 1), Target(user));

        bool acknowledged = await SnmpNotifications.Inform(Oid.Parse("1.3.6.1.6.3.1.1.5.3")).SendAsync(sender, TestContext.Current.CancellationToken);

        Assert.True(acknowledged);
        V3Message inform = Assert.Single(receiver.Asked);
        Assert.Equal(senders, inform.ScopedPdu!.ContextEngineId.ToArray());
        Assert.Equal(EngineId, inform.Security.EngineId.ToArray());           // the receiver is still the authoritative engine
    }

    /// <summary>An acknowledgement naming another context than the inform's is not its acknowledgement.</summary>
    [Fact]
    public async Task An_inform_acknowledged_from_another_context_is_refused()
    {
        UsmUser user = AuthNoPriv();
        byte[] senders = Convert.FromHexString("80001F8880597CD91E858F036B");
        var receiver = new Engine(user) { Answer = (self, request) => self.Respond(request, contextEngineId: EngineId) };
        var sender = new V3SnmpNotificationSender(receiver, RandomRequestIds.Shared, new CounterSaltSource(), new SnmpEngineIdentity(senders, 1), Target(user));

        await Assert.ThrowsAsync<SnmpProtocolException>(
            () => SnmpNotifications.Inform(Oid.Parse("1.3.6.1.6.3.1.1.5.3")).SendAsync(sender, TestContext.Current.CancellationToken));
    }
}
