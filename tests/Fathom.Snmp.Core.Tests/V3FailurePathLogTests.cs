// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom.Snmp;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>The v3 failure paths, driven against a real engine and asserted by their ids.</b> The USM refusals are
/// the ones an operator is least able to diagnose from the outside — every one of them looks like silence
/// unless the manager says which of them happened — so each is a named event rather than a timeout.
/// </summary>
/// <remarks>
/// The engine is a real <see cref="UsmEngine"/> reached through an exchange that hands it the datagram, the
/// harness <c>TimelinessWindowTests</c> established: a genuine authenticated conversation without a socket.
/// <c>EventIdCoverageTests</c> states the rule these satisfy.
/// </remarks>
public sealed class V3FailurePathLogTests
{
    private static readonly SnmpMib Mib = SnmpMib.Default;
    private static readonly byte[] EngineId = [0x80, 0x00, 0x1f, 0x88, 0x04, 0x61, 0x75, 0x74, 0x68];

    private static UsmUser Known() => UsmUsers.Define("operator", u => u.WithAuth(AuthProtocol.HmacSha256, "auth-pass-1234"));

    private static UsmUser Stranger() => UsmUsers.Define("nobody", u => u.WithAuth(AuthProtocol.HmacSha256, "auth-pass-1234"));

    private static SnmpVariableSet Served() => SnmpVariableSet.From(
        [new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1"u8.ToArray()))], Mib);

    /// <summary>An exchange that is the engine: the request datagram goes straight to <c>ProcessAsync</c>.</summary>
    private sealed class EngineExchange(UsmEngine engine, ISnmpAgent agent) : ISnmpExchange
    {
        public async ValueTask<ReadOnlyMemory<byte>> ExchangeAsync(
            ReadOnlyMemory<byte> request, int requestId, IPEndPoint target, TimeSpan timeout, CancellationToken ct)
            => await engine.ProcessAsync(request, agent, ct).ConfigureAwait(false) ?? ReadOnlyMemory<byte>.Empty;

        public ValueTask SendAsync(ReadOnlyMemory<byte> datagram, IPEndPoint target, CancellationToken ct = default)
            => ValueTask.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>
    /// <b>1106.</b> An engine that refuses the credential answers with a <c>usmStats</c> Report, and the
    /// channel surfaces that by name — the refusal is said, and raised as
    /// <see cref="SnmpAuthenticationException"/> rather than delivered as the timeout a silent agent gives.
    /// </summary>
    [Fact]
    public async Task An_engine_that_refuses_the_credential_is_logged_as_an_authentication_failure()
    {
        var provider = new FakeLoggerProvider();
        var engine = new UsmEngine(EngineId, [Known()]);
        var exchange = new EngineExchange(engine, new SnmpAgent(Served()));

        await using var channel = new V3SnmpChannel(
            exchange, RandomRequestIds.Shared, new CounterSaltSource(), new UsmEngineCache(),
            new SnmpTarget
            {
                Name = "core-1",
                EndPoint = new IPEndPoint(IPAddress.Loopback, 161),
                Version = SnmpVersion.V3,
                User = Stranger(),                       // a user this engine has never heard of
                Timeout = TimeSpan.FromSeconds(5),
                Retries = 0,
            },
            new LoggerFactory([provider]).CreateLogger("Fathom.Wire"));

        SnmpAuthenticationException refused = await Assert.ThrowsAsync<SnmpAuthenticationException>(
            () => channel.ReadAsync([Mib.Reference("sysName.0")], Mib).AsTask());

        Assert.Contains("nobody", refused.Message, StringComparison.Ordinal);
        Assert.Contains(provider.Collector.GetSnapshot(), r => r.Id.Id == 1106);
    }

    /// <summary>
    /// <b>1603.</b> The agent side: a v3 request USM refuses (here a wrong passphrase: usmStatsWrongDigests) is
    /// counted in <see cref="UsmEngine.Stats"/> AND logged, by the counter's name and the source — as the
    /// receiver logs its refusals (1506) — and never with a secret.
    /// </summary>
    /// <remarks>
    /// The read gets ten seconds, as engine discovery's does: with one, a full parallel run timed the client out
    /// during discovery and key derivation, before the agent ever saw the request it was meant to refuse. The
    /// refusal ends the read as soon as the agent's report arrives, so the long timeout costs a passing run nothing.
    /// </remarks>
    [Fact]
    public async Task A_request_the_agent_s_engine_refuses_is_logged_by_its_reason_without_a_secret()
    {
        var log = new FakeLogger();
        var engine = new UsmEngine(EngineId, [Known()]);
        await using var agent = new UdpSnmpListener(new SnmpAgent(Served()), new IPEndPoint(IPAddress.Loopback, 0), logger: log, usm: engine);
        await using var exchange = new UdpSnmpExchange();
        UsmUser wrong = UsmUsers.Define("operator", u => u.WithAuth(AuthProtocol.HmacSha256, "not-the-passphrase"));
        await using var channel = new V3SnmpChannel(
            exchange, RandomRequestIds.Shared, new CounterSaltSource(), new UsmEngineCache(),
            new SnmpTarget { Name = "core-1", EndPoint = agent.EndPoint, Version = SnmpVersion.V3, User = wrong, Retries = 0, Timeout = TimeSpan.FromSeconds(10) });

        await Assert.ThrowsAnyAsync<SnmpException>(async () => await channel.ReadAsync([Mib.Reference("sysName.0")], Mib));

        FakeLogRecord refused = Assert.Single(log.Collector.GetSnapshot(), record => record.Id.Id == 1603);
        Assert.Equal(LogLevel.Warning, refused.Level);
        Assert.Contains("usmStatsWrongDigests", refused.Message, StringComparison.Ordinal);
        Assert.Contains("127.0.0.1", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("not-the-passphrase", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("auth-pass-1234", refused.Message, StringComparison.Ordinal);
        Assert.Equal(1, engine.Stats[UsmStats.WrongDigests]);
    }

    /// <summary>
    /// Engine discovery is the protocol's first step, not a refusal, and is not logged as one. The read must succeed,
    /// so it gets ten seconds: v3 key derivation is CPU-bound, and two seconds missed under a full parallel test run.
    /// </summary>
    [Fact]
    public async Task Engine_discovery_is_not_logged_as_a_refusal()
    {
        var log = new FakeLogger();
        var engine = new UsmEngine(EngineId, [Known()]);
        await using var agent = new UdpSnmpListener(new SnmpAgent(Served()), new IPEndPoint(IPAddress.Loopback, 0), logger: log, usm: engine);
        await using var exchange = new UdpSnmpExchange();
        await using var channel = new V3SnmpChannel(
            exchange, RandomRequestIds.Shared, new CounterSaltSource(), new UsmEngineCache(),
            new SnmpTarget { Name = "core-1", EndPoint = agent.EndPoint, Version = SnmpVersion.V3, User = Known(), Retries = 0, Timeout = TimeSpan.FromSeconds(10) });

        await channel.ReadAsync([Mib.Reference("sysName.0")], Mib);

        Assert.DoesNotContain(log.Collector.GetSnapshot(), record => record.Id.Id == 1603 && record.Message.Contains("UnknownEngineIDs", StringComparison.Ordinal));
    }
}
