// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A correctly signed answer to a different question.</b> Authentication proves who sent a message; it
/// proves nothing about <i>which</i> message it answers. RFC 3412 §7.2 step 12b lists what a manager caches
/// about its outstanding request — the engine, the security model and level, the context — and says plainly
/// that a reply differing in any of them "is discarded without further processing". RFC 3413 §3.1 (2) adds
/// the request-id.
/// </summary>
/// <remarks>
/// <para>
/// Every peer in <see cref="V3ChannelTests"/> behaves, which is the right way to pin discovery, time-sync
/// and the happy path. These are the other half. Each agent here holds the <b>real</b> localized keys, so
/// every reply authenticates perfectly — the lie is never in the signature, it is in the field the signature
/// does not constrain. That is exactly the attack the RFC's cached-data rule exists to stop, and it is
/// invisible to a test whose agent tells the truth.
/// </para>
/// <para>
/// The sharpest is <see cref="An_encrypted_request_answered_in_cleartext_is_refused"/>: an operator who
/// configures AES has no way to learn that a reply arrived in the open, because the codec's own "did this
/// decrypt" answer was being discarded. Privacy that fails silently is worse than no privacy, because it is
/// believed.
/// </para>
/// </remarks>
public sealed class V3HostilePeerTests
{
    private static readonly IPEndPoint Agent = new(IPAddress.Loopback, 161);
    private static readonly byte[] EngineId = [0x80, 0x00, 0x1f, 0x88, 0x80, 0x01, 0x02, 0x03, 0x04];
    private static readonly byte[] OtherEngineId = [0x80, 0x00, 0x1f, 0x88, 0x80, 0x0a, 0x0b, 0x0c, 0x0d];

    /// <summary>Which single fact the peer lies about. Everything else about its reply is correct.</summary>
    private enum Lie
    {
        None,
        RequestId,
        AuthoritativeEngineId,
        SecurityLevel,
        ContextEngineId,
        ContextName,
    }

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

    /// <summary>An authoritative engine that answers with the right keys and one wrong fact.</summary>
    private sealed class LyingV3Agent(UsmUser user, Lie lie) : ISnmpExchange
    {
        private const int Boots = 7;
        private const int Time = 1234;

        public ValueTask<ReadOnlyMemory<byte>> ExchangeAsync(
            ReadOnlyMemory<byte> request, int requestId, IPEndPoint target, TimeSpan timeout, CancellationToken ct)
        {
            UsmCredentials credentials = Credentials(user.Priv);
            V3Message message = V3Codec.Decode(request, _ => credentials, out _, out _);

            // Discovery is unsigned by construction (RFC 3414 §4) and is answered honestly; the lie belongs
            // to the reply, not to the handshake.
            if (message.Security.EngineId.Length == 0)
                return ValueTask.FromResult<ReadOnlyMemory<byte>>(V3Codec.Encode(
                    new V3Message
                    {
                        MessageId = message.MessageId,
                        MaxSize = 65507,
                        SecurityLevel = SnmpSecurityLevel.NoAuthNoPriv,
                        Security = new UsmSecurityParameters { EngineId = EngineId, EngineBoots = Boots, EngineTime = Time, UserName = string.Empty },
                        ScopedPdu = new ScopedPdu
                        {
                            ContextEngineId = EngineId,
                            Pdu = new Pdu
                            {
                                Type = PduType.Report,
                                RequestId = message.ScopedPdu?.Pdu.RequestId ?? 0,
                                Varbinds = [new Varbind(UsmStats.UnknownEngineIds, SnmpValue.Counter32(1))],
                            },
                        },
                    },
                    new UsmCredentials { UserName = string.Empty },
                    stackalloc byte[8]));

            Pdu asked = message.ScopedPdu!.Pdu;
            Pdu answer = asked with
            {
                Type = PduType.Response,
                ErrorStatus = 0,
                ErrorIndex = 0,
                RequestId = lie == Lie.RequestId ? asked.RequestId + 12345 : asked.RequestId,
                Varbinds = [.. asked.Varbinds.Select(v => new Varbind(v.Oid, SnmpValue.OctetString("a value"u8.ToArray())))],
            };

            // A downgrade answers in the clear, under the same auth key, which is what a proxy that holds
            // only half the credentials does — and what an attacker who wants the payload readable does.
            bool downgrade = lie == Lie.SecurityLevel;
            UsmCredentials replyCredentials = downgrade ? Credentials(PrivProtocol.None) : credentials;

            return ValueTask.FromResult<ReadOnlyMemory<byte>>(V3Codec.Encode(
                new V3Message
                {
                    MessageId = message.MessageId,
                    MaxSize = 65507,
                    SecurityLevel = downgrade ? SnmpSecurityLevel.AuthNoPriv : message.SecurityLevel,
                    Security = new UsmSecurityParameters
                    {
                        // Claimed, not signed with: the manager verifies against the key it already holds,
                        // so a forged engine id authenticates perfectly.
                        EngineId = lie == Lie.AuthoritativeEngineId ? OtherEngineId : EngineId,
                        EngineBoots = Boots,
                        EngineTime = Time,
                        UserName = user.UserName,
                    },
                    ScopedPdu = new ScopedPdu
                    {
                        ContextEngineId = lie == Lie.ContextEngineId ? OtherEngineId : EngineId,
                        ContextName = lie == Lie.ContextName ? "a-different-context" : (user.ContextName ?? string.Empty),
                        Pdu = answer,
                    },
                },
                replyCredentials,
                stackalloc byte[8]));
        }

        private UsmCredentials Credentials(PrivProtocol priv) => new()
        {
            UserName = user.UserName,
            Auth = user.Auth,
            Priv = priv,
            AuthKey = UsmCrypto.PasswordToKey(user.Auth, user.AuthPassword, EngineId),
            PrivKey = priv is PrivProtocol.None
                ? Array.Empty<byte>()
                : UsmCrypto.DerivePrivKey(user.Auth, priv, user.PrivPassword, EngineId),
        };

        public ValueTask SendAsync(ReadOnlyMemory<byte> datagram, IPEndPoint target, CancellationToken ct = default)
            => ValueTask.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static async Task<List<SnmpVariableSample>> ReadAsync(Lie lie)
    {
        UsmUser user = AuthPriv();
        await using var channel = new V3SnmpChannel(
            new LyingV3Agent(user, lie), RandomRequestIds.Shared, new CounterSaltSource(), new UsmEngineCache(), Target(user));

        var read = new List<SnmpVariableSample>();
        await foreach (SnmpVariableSample sample in channel.GetAsync(["1.3.6.1.2.1.1.5.0"])) read.Add(sample);
        return read;
    }

    // ── the control: an honest peer is still read ──────────────────────────────────────────────────

    /// <summary>
    /// The peer that lies about nothing is answered normally. Without this, a manager that refused every
    /// reply would satisfy every other test in this class and be useless.
    /// </summary>
    [Fact]
    public async Task An_honest_peer_is_read_normally()
    {
        List<SnmpVariableSample> read = await ReadAsync(Lie.None);

        SnmpVariableSample only = Assert.Single(read);
        Assert.Equal(Oid.Parse("1.3.6.1.2.1.1.5.0"), only.Object.Oid);
    }

    // ── the four facts a reply must match ──────────────────────────────────────────────────────────

    /// <summary>
    /// <b>Privacy that is not delivered must not be believed.</b> The request went out authPriv because the
    /// user carries a privacy passphrase; the reply came back authNoPriv, in the clear, correctly signed.
    /// RFC 3412 §7.2 step 12b makes securityLevel part of the cached data a reply has to match.
    /// </summary>
    /// <remarks>
    /// <c>V3Codec.Decode</c> has always reported this: it takes an <c>out bool decrypted</c>
    /// alongside <c>out bool authenticated</c>. The channel captured the second and discarded the first with
    /// a <c>_</c>, so the one signal that the payload had travelled unprotected was thrown away at the only
    /// place that could act on it.
    /// </remarks>
    [Fact]
    public async Task An_encrypted_request_answered_in_cleartext_is_refused()
    {
        SnmpAuthenticationException refused = await Assert.ThrowsAsync<SnmpAuthenticationException>(() => ReadAsync(Lie.SecurityLevel));

        Assert.Contains("privacy", refused.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(SnmpAuthenticationFailure.UnsupportedSecurityLevel, refused.Reason);       // branched on, not parsed out of the message
        Assert.False(string.IsNullOrEmpty(refused.Target));                                      // and it says which device
        Assert.False(refused.IsTransient);
    }

    /// <summary>
    /// RFC 3413 §3.1 (2): "If the request-id is not equal to the value used in the original request, the
    /// response is discarded." Correlation on the message id alone is not that check — the msgID pairs the
    /// datagrams, the request-id pairs the operations.
    /// </summary>
    [Fact]
    public async Task A_reply_carrying_a_different_request_id_is_refused()
        => await Assert.ThrowsAsync<SnmpProtocolException>(() => ReadAsync(Lie.RequestId));

    /// <summary>
    /// RFC 3412 §7.2 step 12b: the authoritative engine is cached with the outstanding request, and a reply
    /// naming a different one is discarded. Left unchecked it is worse than a wrong answer, because the
    /// clock carried by that foreign engine is then adopted into the cache entry for the real one.
    /// </summary>
    [Fact]
    public async Task A_reply_naming_a_different_authoritative_engine_is_refused()
        => await Assert.ThrowsAsync<SnmpProtocolException>(() => ReadAsync(Lie.AuthoritativeEngineId));

    /// <summary>
    /// RFC 3412 §7.2 step 12b again: contextEngineID and contextName are cached with the request. A reply
    /// from another context is an answer about different objects wearing the same OIDs.
    /// </summary>
    [Fact]
    public async Task A_reply_from_a_different_context_engine_is_refused()
        => await Assert.ThrowsAsync<SnmpProtocolException>(() => ReadAsync(Lie.ContextEngineId));

    /// <inheritdoc cref="A_reply_from_a_different_context_engine_is_refused"/>
    [Fact]
    public async Task A_reply_from_a_different_context_name_is_refused()
        => await Assert.ThrowsAsync<SnmpProtocolException>(() => ReadAsync(Lie.ContextName));
}
