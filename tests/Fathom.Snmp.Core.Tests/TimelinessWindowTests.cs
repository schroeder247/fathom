// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom.Snmp;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>The timeliness window is the whole of SNMPv3 replay protection.</b> USM authenticates a message but
/// does nothing to stop the same authenticated message being sent again: the MAC is still valid, the user is
/// still known, the engine id still matches. What makes a capture useless to an attacker is RFC 3414
/// §3.2(7) — the authoritative engine refuses anything whose <c>msgAuthoritativeEngineTime</c> is more than
/// 150 seconds from its own clock.
/// <para>
/// Found undefended by mutation: widening that constant to 150,000 seconds — turning a two-and-a-half minute
/// replay window into forty-one hours — broke nothing in <c>V3ChannelTests</c> or <c>V3HostilePeerTests</c>,
/// the two classes that test USM. Defect id H17 (September 2026 review).
/// </para>
/// <para>
/// No sockets here. The engine takes an injectable <see cref="TimeProvider"/> and
/// <see cref="UsmEngine.ProcessAsync"/> is the door a datagram arrives at, so a replay is a captured request
/// handed back to the engine after its clock has moved.
/// </para>
/// </summary>
public sealed class TimelinessWindowTests
{
    private static readonly SnmpMib Mib = SnmpMib.Default;
    private static readonly byte[] EngineId = [0x80, 0x00, 0x1f, 0x88, 0x04, 0x74, 0x69, 0x6d, 0x65];

    private static UsmUser Operator() => UsmUsers.Define("operator", u => u
        .WithAuth(AuthProtocol.HmacSha256, "auth-pass-1234")
        .WithPriv(PrivProtocol.Aes128, "priv-pass-1234"));

    private static SnmpVariableSet Served() => SnmpVariableSet.From(
        [new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1"u8.ToArray()))], Mib);

    /// <summary>
    /// An exchange that is the engine: it records every request datagram and answers it by handing the bytes
    /// straight to <see cref="UsmEngine.ProcessAsync"/>. That gives the test a real, authenticated,
    /// correctly-salted v3 request to replay without a socket or a second process.
    /// </summary>
    private sealed class EngineExchange(UsmEngine engine, ISnmpAgent agent) : ISnmpExchange
    {
        public List<ReadOnlyMemory<byte>> Sent { get; } = [];

        /// <summary>The engine answering now; replacing it is the agent restarting.</summary>
        public UsmEngine Engine { get; set; } = engine;

        public async ValueTask<ReadOnlyMemory<byte>> ExchangeAsync(
            ReadOnlyMemory<byte> request, int requestId, IPEndPoint target, TimeSpan timeout, CancellationToken ct)
        {
            Sent.Add(request.ToArray());
            return await Engine.ProcessAsync(request, agent, ct).ConfigureAwait(false) ?? ReadOnlyMemory<byte>.Empty;
        }

        public ValueTask SendAsync(ReadOnlyMemory<byte> datagram, IPEndPoint target, CancellationToken ct = default)
            => ValueTask.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static V3SnmpChannel Channel(EngineExchange exchange, UsmUser user, UsmEngineCache? engines = null, TimeProvider? clock = null, ILogger? logger = null) => new(
        exchange, RandomRequestIds.Shared, new CounterSaltSource(), engines ?? new UsmEngineCache(clock),
        new SnmpTarget
        {
            Name = "core-1",
            EndPoint = new IPEndPoint(IPAddress.Loopback, 161),
            Version = SnmpVersion.V3,
            User = user,
            Timeout = TimeSpan.FromSeconds(5),
            Retries = 0,
        }, logger, clock);

    /// <summary>The engine's own view of a reply, so the test can tell a Report from an answer.</summary>
    /// <remarks>
    /// A Report is authenticated but never encrypted (RFC 3414 §3.2(7)), so the privacy key is not needed to
    /// read one — but supplying it lets the same helper decode a successful authPriv answer too.
    /// </remarks>
    private static V3Message Decode(ReadOnlyMemory<byte> datagram, UsmUser user) =>
        V3Codec.Decode(datagram, (_, name) => name != user.UserName ? null : new UsmCredentials
        {
            UserName = user.UserName,
            Auth = user.Auth,
            Priv = user.Priv,
            AuthKey = UsmCrypto.PasswordToKey(user.Auth, user.AuthPassword, EngineId),
            PrivKey = UsmCrypto.DerivePrivKey(user.Auth, user.Priv, user.PrivPassword, EngineId),
        }, out _, out _);

    /// <summary>
    /// <b>H17.</b> A captured authPriv request, replayed after the window has passed, is refused with
    /// <c>usmStatsNotInTimeWindows</c> rather than answered. Everything about the datagram is still valid —
    /// the MAC verifies, the user exists, the engine id matches — and the clock is the only thing that has
    /// changed, which is exactly the situation the window exists for.
    /// </summary>
    [Fact]
    public async Task A_captured_request_replayed_outside_the_window_is_refused()
    {
        var clock = new FakeTimeProvider();
        UsmUser user = Operator();
        var engine = new UsmEngine(EngineId, [user], engineBoots: 1, timeProvider: clock);
        var agent = new SnmpAgent(Served());
        var exchange = new EngineExchange(engine, agent);

        await using (V3SnmpChannel channel = Channel(exchange, user))
        {
            SnmpVariableSet read = await channel.ReadAsync([Mib.Reference("sysName.0")], Mib);
            Assert.NotEmpty(read);      // the setup is real: an honest request is answered
        }

        ReadOnlyMemory<byte> captured = exchange.Sent[^1];
        clock.Advance(TimeSpan.FromSeconds(200));       // past RFC 3414 §3.2(7)'s 150

        byte[]? replied = await engine.ProcessAsync(captured, agent);

        Assert.NotNull(replied);
        V3Message answer = Decode(replied!, user);
        Assert.NotNull(answer.ScopedPdu?.Pdu);
        Assert.Contains(answer.ScopedPdu!.Pdu!.Varbinds, v => v.Oid == UsmStats.NotInTimeWindows);
    }

    /// <summary>
    /// <b>H17.</b> And a replay <i>inside</i> the window is still answered, so the refusal above is the
    /// window doing its job rather than the engine refusing every repeat. Without this, setting the window
    /// to zero would pass the test above and break every real deployment.
    /// </summary>
    [Fact]
    public async Task A_replay_inside_the_window_is_still_answered()
    {
        var clock = new FakeTimeProvider();
        UsmUser user = Operator();
        var engine = new UsmEngine(EngineId, [user], engineBoots: 1, timeProvider: clock);
        var agent = new SnmpAgent(Served());
        var exchange = new EngineExchange(engine, agent);

        await using (V3SnmpChannel channel = Channel(exchange, user))
        {
            await channel.ReadAsync([Mib.Reference("sysName.0")], Mib);
        }

        ReadOnlyMemory<byte> captured = exchange.Sent[^1];
        clock.Advance(TimeSpan.FromSeconds(60));        // well inside 150

        byte[]? replied = await engine.ProcessAsync(captured, agent);

        Assert.NotNull(replied);
        V3Message answer = Decode(replied!, user);
        Assert.NotNull(answer.ScopedPdu?.Pdu);
        Assert.DoesNotContain(answer.ScopedPdu!.Pdu!.Varbinds, v => v.Oid == UsmStats.NotInTimeWindows);
    }

    // ── an agent that restarts without keeping snmpEngineBoots ─────────────────────────────────────

    /// <summary>
    /// <b>M5.</b> Many devices do not persist <c>snmpEngineBoots</c>: they restart with the same engine id, the
    /// same boots and a clock back at zero. The manager's notion of the engine's clock is then far ahead of
    /// the engine's, the engine answers every request with an authenticated <c>usmStatsNotInTimeWindows</c>
    /// Report carrying its real clock, and RFC 3414 §3.2(7b) forbids moving the local notion backwards on it —
    /// so every read failed "outside the time window (possible replay)" until the process restarted. The
    /// manager now discovers the engine again from nothing, once, logs that its clock went backwards, and
    /// reads; the read is answered.
    /// </summary>
    [Theory]
    [InlineData(1, 1)]      // the same boots, the clock back at zero
    [InlineData(5, 1)]      // boots back to 1: a device that never kept them, after five kept restarts
    public async Task A_manager_recovers_when_the_agent_restarts_without_keeping_its_boots(int bootsBefore, int bootsAfter)
    {
        var clock = new FakeTimeProvider();
        var provider = new FakeLoggerProvider();
        UsmUser user = Operator();
        var agent = new SnmpAgent(Served());
        var exchange = new EngineExchange(new UsmEngine(EngineId, [user], engineBoots: bootsBefore, timeProvider: clock), agent);
        var engines = new UsmEngineCache(clock);
        ILogger logger = new LoggerFactory([provider]).CreateLogger("Fathom.Wire");

        await using (V3SnmpChannel before = Channel(exchange, user, engines, clock, logger))
            Assert.NotEmpty(await before.ReadAsync([Mib.Reference("sysName.0")], Mib));

        clock.Advance(TimeSpan.FromMinutes(20));                                               // far past the 150 s window
        exchange.Engine = new UsmEngine(EngineId, [user], engineBoots: bootsAfter, timeProvider: clock);   // restarted: clock at zero

        await using V3SnmpChannel after = Channel(exchange, user, engines, clock, logger);
        SnmpVariableSet read = await after.ReadAsync([Mib.Reference("sysName.0")], Mib);

        Assert.Equal("core-1", read.Get<string>("sysName.0"));
        FakeLogRecord warned = Assert.Single(provider.Collector.GetSnapshot(), r => r.Id.Id == 1110);
        Assert.Equal(LogLevel.Warning, warned.Level);

        // And the recovered clock is the engine's own: the next read needs no recovery at all.
        int recoveries = provider.Collector.GetSnapshot().Count(r => r.Id.Id == 1110);
        await after.ReadAsync([Mib.Reference("sysName.0")], Mib);
        Assert.Equal(recoveries, provider.Collector.GetSnapshot().Count(r => r.Id.Id == 1110));
    }

    /// <summary>
    /// <b>Replay protection stays.</b> The recovery is for a Report saying the manager's clock is wrong — never
    /// for an answer. A captured, authenticated <i>response</i> whose clock is behind what the manager has seen
    /// is still refused as a possible replay, and nothing is rediscovered on its word.
    /// </summary>
    [Fact]
    public async Task A_replayed_answer_behind_the_known_clock_is_still_refused()
    {
        var clock = new FakeTimeProvider();
        var provider = new FakeLoggerProvider();
        UsmUser user = Operator();
        var agent = new SnmpAgent(Served());
        var engine = new UsmEngine(EngineId, [user], engineBoots: 1, timeProvider: clock);
        var exchange = new EngineExchange(engine, agent);
        var engines = new UsmEngineCache(clock);
        ILogger logger = new LoggerFactory([provider]).CreateLogger("Fathom.Wire");

        await using V3SnmpChannel channel = Channel(exchange, user, engines, clock, logger);
        await channel.ReadAsync([Mib.Reference("sysName.0")], Mib);
        byte[] staleAnswer = (await engine.ProcessAsync(exchange.Sent[^1], agent))!;   // an answer, captured now
        clock.Advance(TimeSpan.FromMinutes(20));

        var replaying = new ReplayingExchange(staleAnswer);
        await using V3SnmpChannel replayed = new(replaying, RandomRequestIds.Shared, new CounterSaltSource(), engines,
            new SnmpTarget { Name = "core-1", EndPoint = new IPEndPoint(IPAddress.Loopback, 161), Version = SnmpVersion.V3, User = user, Retries = 0 },
            logger, clock);

        await Assert.ThrowsAsync<SnmpAuthenticationException>(() => replayed.ReadAsync([Mib.Reference("sysName.0")], Mib).AsTask());
        Assert.DoesNotContain(provider.Collector.GetSnapshot(), r => r.Id.Id == 1110);
    }

    /// <summary>An on-path replayer: every request is answered with the same captured datagram.</summary>
    private sealed class ReplayingExchange(byte[] captured) : ISnmpExchange
    {
        public ValueTask<ReadOnlyMemory<byte>> ExchangeAsync(ReadOnlyMemory<byte> request, int requestId, IPEndPoint target, TimeSpan timeout, CancellationToken ct)
            => ValueTask.FromResult<ReadOnlyMemory<byte>>(captured);

        public ValueTask SendAsync(ReadOnlyMemory<byte> datagram, IPEndPoint target, CancellationToken ct = default) => ValueTask.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
