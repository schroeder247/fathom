// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Polly;

using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// Outbound notifications begin here: <see cref="Trap(Oid)"/> and <see cref="Inform(Oid)"/> start the fluent
/// builder, and the two OIDs of the RFC 3416 §4.2.6 preamble it assembles are named here too. This is the
/// only public <c>SnmpNotifications</c> in any Fathom namespace, so <c>using Fathom; using Fathom.Snmp;</c>
/// leaves it unambiguous.
/// </summary>
public static class SnmpNotifications
{
    // The wire defines these once, because its v1 translation reads and writes them. This is their public name.

    /// <summary><c>sysUpTime.0</c> — the first varbind of every SNMPv2 notification.</summary>
    public static readonly Oid SysUpTime0 = SnmpNotificationPreamble.SysUpTime0;
    /// <summary><c>snmpTrapOID.0</c> — the second varbind; its value is the notification's identity.</summary>
    public static readonly Oid SnmpTrapOid0 = SnmpNotificationPreamble.SnmpTrapOid0;

    /// <summary>
    /// How long this process has been up: the <c>sysUpTime.0</c> a notification carries when its builder is
    /// given none. The operating system's record of when the process started is read once; from then on the
    /// uptime is counted on the monotonic clock, so it never steps back when the wall clock is adjusted -- a
    /// receiver reads a <c>sysUpTime</c> that goes backwards as the sender having restarted (RFC 3418).
    /// </summary>
    public static TimeSpan ProcessUptime => Started.Value.UpThen + TimeProvider.System.GetElapsedTime(Started.Value.Then);

    private static readonly Lazy<(TimeSpan UpThen, long Then)> Started = new(() =>
    {
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        long then = TimeProvider.System.GetTimestamp();
        TimeSpan up = TimeProvider.System.GetUtcNow() - new DateTimeOffset(self.StartTime.ToUniversalTime(), TimeSpan.Zero);
        return (up > TimeSpan.Zero ? up : TimeSpan.Zero, then);
    });

    /// <summary>Begin a fluent <c>SNMPv2-Trap</c> (unacknowledged) for the given notification OID.</summary>
    /// <param name="trapOid">The notification's identity (<c>snmpTrapOID.0</c>).</param>
    public static SnmpNotificationBuilder Trap(Oid trapOid) => new(PduType.TrapV2, trapOid, null);
    /// <summary>Begin a fluent <c>InformRequest</c> (acknowledged) for the given notification OID.</summary>
    /// <param name="trapOid">The notification's identity (<c>snmpTrapOID.0</c>).</param>
    public static SnmpNotificationBuilder Inform(Oid trapOid) => new(PduType.InformRequest, trapOid, null);

    /// <summary>Begin a fluent trap from a MIB's own type: <c>SnmpNotifications.Trap(new IfMib.LinkDownNotification { IfIndex = 3 })</c>.</summary>
    /// <typeparam name="TNotification">The generated record.</typeparam>
    /// <param name="notification">What happened: its identity and its payload.</param>
    public static SnmpNotificationBuilder Trap<TNotification>(TNotification notification) where TNotification : IMibNotification<TNotification>
        => Trap(TNotification.Definition.Oid).Add(Payload(notification));

    /// <summary>Begin a fluent inform from a MIB's own type.</summary>
    /// <typeparam name="TNotification">The generated record.</typeparam>
    /// <param name="notification">What happened: its identity and its payload.</param>
    public static SnmpNotificationBuilder Inform<TNotification>(TNotification notification) where TNotification : IMibNotification<TNotification>
        => Inform(TNotification.Definition.Oid).Add(Payload(notification));

    internal static IEnumerable<Varbind> Payload<TNotification>(TNotification notification) where TNotification : IMibNotification<TNotification>
        => (notification ?? throw new ArgumentNullException(nameof(notification))).ToVarbinds();

    /// <summary>
    /// Begin a fluent trap <b>bound to</b> <paramref name="sender"/>, so the builder can send itself.
    /// <para>
    /// This is the seam <c>sender.Trap(oid)</c> forwards to, for every <see cref="ISnmpNotificationSender"/>. The interface configurations outside implementations — "test doubles and third-party senders
    /// handed to <see cref="SnmpNotificationSenderCollection"/>" — but the only way to bind a builder to a sender was an
    /// internal constructor, so an implementation outside this assembly could return only an UNBOUND
    /// builder, whose <c>SendAsync()</c> throws. A collection fanned out over such senders therefore failed on
    /// the send, not at composition, and the collection\'s own error handling catches timeouts rather than that.
    /// </para>
    /// </summary>
    /// <param name="trapOid">The notification's identity (<c>snmpTrapOID.0</c>).</param>
    /// <param name="sender">The sender the built notification is sent through.</param>
    public static SnmpNotificationBuilder Trap(Oid trapOid, ISnmpNotificationSender sender)
        => new(PduType.TrapV2, trapOid, sender ?? throw new ArgumentNullException(nameof(sender)));

    /// <summary>
    /// The one statement of what each version can carry: v1 has traps but no acknowledged notification
    /// (RFC 1157 defines no InformRequest), v2c has both. Checked where a version becomes known — at
    /// <c>Build()</c> for an explicit <c>WithVersion</c>, at send time when the target's version stamps on.
    /// </summary>
    /// <param name="version">The version the notification will be sent at.</param>
    /// <param name="kind">The notification kind.</param>
    public static void RequireSendable(SnmpVersion version, PduType kind)
    {
        if (version == SnmpVersion.V1 && kind == PduType.InformRequest)
            throw new NotSupportedException("RFC 1157 has no InformRequest — an acknowledged notification needs v2c or v3");
    }

    /// <summary>Begin a fluent inform bound to <paramref name="sender"/> — see <see cref="Trap(Oid, ISnmpNotificationSender)"/>.</summary>
    /// <param name="trapOid">The notification's identity (<c>snmpTrapOID.0</c>).</param>
    /// <param name="sender">The sender the built notification is sent through.</param>
    public static SnmpNotificationBuilder Inform(Oid trapOid, ISnmpNotificationSender sender)
        => new(PduType.InformRequest, trapOid, sender ?? throw new ArgumentNullException(nameof(sender)));
}

/// <summary>
/// A fluent builder for an outbound <see cref="SnmpNotification"/>. It keeps the RFC 3416 preamble
/// (<c>sysUpTime.0</c>, <c>snmpTrapOID.0</c>) as the notification's own properties and appends your payload
/// varbinds — so you name the event and its data, never the wire layout:
/// <c>SnmpNotifications.Trap(oid).WithUptime(t).Add(..).Build()</c>. Send the built notification through one
/// sender (<see cref="SendAsync(ISnmpNotificationSender, CancellationToken)"/>), through every sender of a
/// collection (<see cref="SendAsync(SnmpNotificationSenderCollection, CancellationToken)"/>), or — when minted from a
/// sender's own <c>sender.Trap(oid)</c> or <c>sender.Inform(oid)</c> — directly with
/// <see cref="SendAsync(CancellationToken)"/>.
/// </summary>
public sealed class SnmpNotificationBuilder
{
    private readonly PduType _kind;
    private readonly Oid _trapOid;
    private readonly ISnmpNotificationSender? _notifier;
    private readonly List<Varbind> _payload = new();
    private TimeSpan? _uptime;                   // null = how long this process has been up
    private string? _community;                  // null = the sender's target decides
    private SnmpVersion? _version;               // null = the sender's target decides

    internal SnmpNotificationBuilder(PduType kind, Oid trapOid, ISnmpNotificationSender? sender)
    {
        _kind = kind;
        _trapOid = trapOid;
        _notifier = sender;
    }

    /// <summary>
    /// Set <c>sysUpTime.0</c> (the sender's uptime at the moment of the event). Not given, it is how long this
    /// process has been up when the notification is built — the sender's own clock, as RFC 3416 §4.2.6 means it.
    /// </summary>
    public SnmpNotificationBuilder WithUptime(TimeSpan uptime) { _uptime = uptime; return this; }
    /// <summary>Set the v1/v2c community explicitly (otherwise the sending target's community is used).</summary>
    public SnmpNotificationBuilder WithCommunity(string community) { _community = community; return this; }
    /// <summary>Set the protocol version explicitly (otherwise the sending target's version is used).</summary>
    public SnmpNotificationBuilder WithVersion(SnmpVersion version) { _version = version; return this; }
    /// <summary>Append a payload varbind by OID.</summary>
    public SnmpNotificationBuilder Add(Oid oid, SnmpValue value) { _payload.Add(new Varbind(oid, value)); return this; }
    /// <summary>Append a payload varbind.</summary>
    public SnmpNotificationBuilder Add(Varbind varbind) { _payload.Add(varbind); return this; }
    /// <summary>Append several payload varbinds.</summary>
    public SnmpNotificationBuilder Add(IEnumerable<Varbind> varbinds) { _payload.AddRange(varbinds); return this; }

    /// <summary>
    /// Materialize the <see cref="SnmpNotification"/>: the kind, identity, uptime and payload, with
    /// <see cref="SnmpNotification.Version"/>/<see cref="SnmpNotification.Community"/> set only when chosen
    /// explicitly (otherwise the sending target stamps them) and no <see cref="SnmpNotification.Source"/> yet.
    /// </summary>
    public SnmpNotification Build()
    {
        // A v1 trap is legal: the codec writes the RFC 1157 Trap-PDU from this v2 shape (RFC 3584 §3.2).
        // A v1 INFORM is not a translation problem — RFC 1157 simply has no acknowledged notification.
        if (_version == SnmpVersion.V1) SnmpNotifications.RequireSendable(SnmpVersion.V1, _kind);
        return new SnmpNotification(null, _version, _kind, _trapOid, _uptime ?? SnmpNotifications.ProcessUptime, _payload.ToArray()) { Community = _community };
    }

    /// <summary>Send via the sender this builder came from. Returns true for a trap, or the ack for an inform.</summary>
    public Task<bool> SendAsync(CancellationToken cancellationToken = default)
        => _notifier is null
            ? throw new InvalidOperationException("this builder is not bound to a sender; use a SnmpNotificationSender.Trap()/Inform() to send, or SendAsync(sender)")
            : _notifier.SendAsync(Build(), cancellationToken);

    /// <summary>Build and send through <paramref name="sender"/>. Returns true for a trap, or the ack for an inform.</summary>
    public Task<bool> SendAsync(ISnmpNotificationSender sender, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sender);
        return sender.SendAsync(Build(), cancellationToken);
    }

    /// <summary>
    /// Build once and send through every sender of <paramref name="senders"/> concurrently — one verdict
    /// <b>per destination</b>: a manager that timed out or was unreachable is one <c>false</c> among the
    /// trues, never an exception that loses the rest (the same degrade-per-target rule a wide read follows).
    /// </summary>
    public async Task<IReadOnlyList<(SnmpTarget Target, bool Ok)>> SendAsync(SnmpNotificationSenderCollection senders, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(senders);
        SnmpNotification notification = Build();
        return await Task.WhenAll(senders.Select(async n =>
        {
            try { return (n.Target, await n.SendAsync(notification, cancellationToken).ConfigureAwait(false)); }
            catch (Exception ex) when (ex is TimeoutException or SocketException) { return (n.Target, false); }
        })).ConfigureAwait(false);
    }
}

/// <summary>Sends notifications to one destination (a trap sink) — the outbound mirror of a channel.</summary>
public interface ISnmpNotificationSender
{
    /// <summary>Where notifications are sent.</summary>
    SnmpTarget Target { get; }

    /// <summary>
    /// Send a notification. On the interface so any implementation — including test doubles and
    /// third-party senders handed to <see cref="SnmpNotificationSenderCollection"/> — can be the send seam, not just the
    /// built-in <see cref="SnmpNotificationSender"/>. The target stamps the wire facts the notification leaves null
    /// (<see cref="SnmpNotification.Version"/>, <see cref="SnmpNotification.Community"/>). Returns true for a
    /// trap, or whether the inform was acknowledged.
    /// </summary>
    Task<bool> SendAsync(SnmpNotification notification, CancellationToken cancellationToken = default);
}

/// <summary>
/// <b>A sender begins its own notifications</b>: <c>sender.Trap(oid)…SendAsync()</c>, a builder already bound to it.
/// </summary>
/// <remarks>
/// They were default interface members, which C# reaches only through the interface: on a variable typed as the
/// <see cref="SnmpNotificationSender"/> a factory returns, <c>sender.Trap(oid)</c> did not compile (CS1061). As
/// extension members of the interface they are one definition that every sender has, whatever its variable says,
/// and still no implementer writes the binding, which only <see cref="SnmpNotifications.Trap(Oid, ISnmpNotificationSender)"/>
/// can make.
/// </remarks>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1034:Nested types should not be visible", Justification = "C# 14 extension blocks compile to nested marker types; there is no nested type in the source")]
public static class SnmpNotificationSenderExtensions
{
    /// <param name="sender">The sender the notification goes through.</param>
    extension(ISnmpNotificationSender sender)
    {
        /// <summary>Begin a fluent trap to this destination — a builder already bound to this sender.</summary>
        /// <param name="trapOid">The notification's identity (<c>snmpTrapOID.0</c>).</param>
        public SnmpNotificationBuilder Trap(Oid trapOid) => SnmpNotifications.Trap(trapOid, sender);

        /// <summary>Begin a fluent inform to this destination — a builder already bound to this sender.</summary>
        /// <param name="trapOid">The notification's identity (<c>snmpTrapOID.0</c>).</param>
        public SnmpNotificationBuilder Inform(Oid trapOid) => SnmpNotifications.Inform(trapOid, sender);

        /// <summary>Begin a fluent trap from a MIB's own type: <c>sender.Trap(new IfMib.LinkDownNotification { IfIndex = 3 }).SendAsync()</c>.</summary>
        /// <typeparam name="TNotification">The generated record.</typeparam>
        /// <param name="notification">What happened: its identity and its payload.</param>
        public SnmpNotificationBuilder Trap<TNotification>(TNotification notification) where TNotification : IMibNotification<TNotification>
            => SnmpNotifications.Trap(TNotification.Definition.Oid, sender).Add(SnmpNotifications.Payload(notification));

        /// <summary>Begin a fluent inform from a MIB's own type.</summary>
        /// <typeparam name="TNotification">The generated record.</typeparam>
        /// <param name="notification">What happened: its identity and its payload.</param>
        public SnmpNotificationBuilder Inform<TNotification>(TNotification notification) where TNotification : IMibNotification<TNotification>
            => SnmpNotifications.Inform(TNotification.Definition.Oid, sender).Add(SnmpNotifications.Payload(notification));
    }
}

/// <summary>
/// Emits notifications to a destination over the shared transport. A trap is fire-and-forget; an inform is an
/// acknowledged exchange (same retransmit path as a request). Cheap to construct — it holds only the shared
/// substrate plus its target. Fan out to many managers with <see cref="SnmpNotificationSenderCollection"/>.
/// </summary>
public sealed class SnmpNotificationSender : ISnmpNotificationSender
{
    private readonly ISnmpExchange _transport;
    private readonly ISnmpCodec _codec;
    private readonly IRequestIdSource _ids;
    private readonly ILogger _logger;
    private readonly SnmpClientTelemetry _telemetry;

    /// <summary>Create a sender for <paramref name="target"/> over the shared substrate, measured on <paramref name="metrics"/> or on the package's own meter.</summary>
    public SnmpNotificationSender(ISnmpExchange transport, ISnmpCodec codec, IRequestIdSource ids, SnmpTarget target, ILogger? logger = null, FathomMetrics? metrics = null)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _codec = codec ?? throw new ArgumentNullException(nameof(codec));
        _ids = ids ?? throw new ArgumentNullException(nameof(ids));
        Target = target ?? throw new ArgumentNullException(nameof(target));
        _logger = logger ?? NullLogger.Instance;
        _telemetry = new SnmpClientTelemetry(target, transport, metrics, TimeProvider.System);
    }

    /// <inheritdoc/>
    public SnmpTarget Target { get; }

    internal TsmCodec? TransportSecurity => _codec as TsmCodec;

    // Trap/Inform are the interface's extension members (SnmpNotificationSenderExtensions), for this sender and every other.

    /// <inheritdoc/>
    public async Task<bool> SendAsync(SnmpNotification notification, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(notification);
        return await _telemetry.NotifyAsync(notification, notification.Version ?? Target.Version, () => DeliverAsync(notification, cancellationToken)).ConfigureAwait(false);
    }

    private async Task<bool> DeliverAsync(SnmpNotification notification, CancellationToken cancellationToken)
    {
        int id = _ids.NextId();
        // The target supplies wire facts the notification didn't set explicitly — never overwrite an explicit choice.
        SnmpVersion version = notification.Version ?? Target.Version;
        SnmpNotifications.RequireSendable(version, notification.Kind);   // the target's version just stamped on
        SnmpMessage stamped = notification.ToMessage(version, (notification.Community.IsEmpty ? Target.Community : notification.Community).Reveal(), id);
        // RFC 3584 §3.2 (2): a trap leaving at version 1 from where it originates names this entity's address.
        if (version == SnmpVersion.V1) stamped = stamped with { Pdu = TrapV1Translation.Originating(stamped.Pdu, SourceAddress(Target.ResolvedEndPoint)) };
        using var buffer = new PooledBufferWriter();
        _codec.Encode(stamped, buffer);

        if (stamped.Pdu.Type == PduType.InformRequest)
        {
            using FathomMetrics.ActiveRequest _ = _telemetry.Request();
            // RFC 3413 §3.3: an inform is RETRANSMITTED until acknowledged, up to a maximum. That is the one
            // way it differs from a trap, and the only reason to pay for one — an inform sent once is
            // at-most-once delivery wearing a confirmation's clothes, and a single dropped datagram loses
            // the alarm. The receiving side's own trade depends on this: a receiver buffers before it
            // acknowledges precisely so that a spool failure becomes a retransmit rather than a silent loss.
            //
            // Retain the logical request-id and refresh a v3 transport envelope on each attempt.
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    int messageId = id;
                    ReadOnlyMemory<byte> bytes = buffer.WrittenMemory;
                    if (attempt > 0 && _codec is TsmCodec secure)
                    {
                        messageId = _ids.NextId();
                        bytes = secure.Encode(stamped, messageId);
                    }
                    ReadOnlyMemory<byte> reply = await _transport
                        .ExchangeAsync(bytes, messageId, Target.ResolvedEndPoint, Target.Timeout, cancellationToken)
                        .ConfigureAwait(false);
                    SnmpMessage ack = _codec is TsmCodec transport ? transport.ParseResponse(reply, messageId) : _codec.Parse(reply);
                    return ack.Pdu is { Type: PduType.Response, ErrorStatus: 0 } && ack.Pdu.RequestId == id
                        && (_codec is TsmCodec || (ack.Version == stamped.Version && ack.Community == stamped.Community));
                }
                catch (Exception malformed) when (malformed is Fathom.Asn.BerException or FormatException or SnmpProtocolException)
                {
                    return false;
                }
                // The exchange says "did not answer" in the SDK's vocabulary, SnmpUnreachableException, never as a
                // raw TimeoutException -- a loop catching the latter never retransmitted, and let the failure
                // escape instead of returning false. Found under the debugger, 2026-09-08.
                catch (SnmpUnreachableException) when (attempt < Target.Retries)
                {
                    _logger.Retransmitting(PduType.InformRequest, Target.ResolvedEndPoint, attempt + 1, Target.Retries, id);
                    _telemetry.Retransmitted(attempt + 1);
                }
                catch (SnmpUnreachableException)
                {
                    _logger.InformUnacknowledged(Target.ResolvedEndPoint, Target.Retries + 1);
                    return false; // unacknowledged after every attempt — the caller decides what that means
                }
            }
        }

        await _transport.SendAsync(buffer.WrittenMemory, Target.ResolvedEndPoint, cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// The address this host sends from to reach <paramref name="manager"/> — its own address as that manager
    /// sees it, which is what an RFC 1157 agent-addr is for. Connecting a UDP socket sends nothing: it has the
    /// host choose, by its routing, the local address a datagram to that destination leaves from, and the
    /// socket then says which. The substrate's sockets are bound to no address in particular and so cannot
    /// say; and of a host's several addresses this is the one a manager can match against the datagram's source.
    /// </summary>
    private static IPAddress SourceAddress(IPEndPoint manager)
    {
        try
        {
            using var route = new Socket(manager.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
            route.Connect(manager);
            return ((IPEndPoint)route.LocalEndPoint!).Address;
        }
        catch (SocketException)
        {
            // No route to learn an address by. The header then says 0.0.0.0, RFC 3584's "not said", and the
            // send that follows is what reports the route.
            return IPAddress.Any;
        }
    }
}

/// <summary>Mints <see cref="SnmpNotificationSender"/>s over the shared substrate — the outbound mirror of <see cref="ISnmpChannelFactory"/>.</summary>
public interface ISnmpNotificationSenderFactory
{
    /// <summary>A sender that sends to <paramref name="target"/>.</summary>
    ISnmpNotificationSender Create(SnmpTarget target);

    /// <summary>Send through the selected environment's exchange when available.</summary>
    /// <param name="target">The resolved manager.</param>
    /// <param name="path">The manager's qualified path, or null for a standalone endpoint.</param>
    ISnmpNotificationSender Create(SnmpTarget target, string? path) => Create(target);

    /// <summary>A sender per destination, as one collection — for fanning a single notification out to every manager concurrently (<see cref="SnmpNotificationBuilder.SendAsync(SnmpNotificationSenderCollection, CancellationToken)"/>).</summary>
    SnmpNotificationSenderCollection CreateSenders(IEnumerable<SnmpTarget> targets);
}

/// <summary>Default <see cref="ISnmpNotificationSenderFactory"/> over the shared transport/codec/id-source.</summary>
public sealed class SnmpNotificationSenderFactory : ISnmpNotificationSenderFactory
{
    private readonly ISnmpExchange _transport;
    private readonly ISnmpCodec _codec;
    private readonly IRequestIdSource _ids;
    private readonly ILoggerFactory? _loggerFactory;
    private readonly ISaltSource? _salt;
    private readonly FathomMetrics? _metrics;
    private readonly UsmEngineCache? _engines;
    private readonly Lazy<SnmpEngineIdentity> _identity;

    /// <summary>Create the factory over the shared substrate (v1/v2c targets only).</summary>
    public SnmpNotificationSenderFactory(ISnmpExchange transport, ISnmpCodec codec, IRequestIdSource ids, ILoggerFactory? loggerFactory = null)
        : this(transport, codec, ids, loggerFactory, null, null, null)
    {
    }

    /// <summary>The DI form: with the v3 pieces, v3 targets get a <see cref="V3SnmpNotificationSender"/>.</summary>
    internal SnmpNotificationSenderFactory(ISnmpExchange transport, ISnmpCodec codec, IRequestIdSource ids, ILoggerFactory? loggerFactory,
        ISaltSource? salt, UsmEngineCache? engines, SnmpEngineIdentity? identity, FathomMetrics? metrics = null)
    {
        _metrics = metrics;
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _codec = codec ?? throw new ArgumentNullException(nameof(codec));
        _ids = ids ?? throw new ArgumentNullException(nameof(ids));
        _loggerFactory = loggerFactory;
        _salt = salt;
        _engines = engines;
        // Traps sent at v3 are authoritative on OUR side, so they need an engine identity. A registered
        // SnmpEngineIdentity is the durable one (persist it — RFC 3414 §2.2); absent that, one ephemeral
        // identity per factory keeps a process's traps coherent (32473 is the RFC 5612 example enterprise).
        // One identity, so one clock: a sender is minted per call, and each tells the identity's engine time.
        _identity = new Lazy<SnmpEngineIdentity>(() => identity ?? SnmpEngineIdentity.Create(32473));
    }

    /// <inheritdoc/>
    public ISnmpNotificationSender Create(SnmpTarget target) => Create(target, null);

    internal Func<string, ISnmpExchange>? EnvironmentExchange { get; init; }

    /// <inheritdoc/>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "The sender keeps the resilient exchange. It owns no sockets and its DisposeAsync is a no-op.")]
    public ISnmpNotificationSender Create(SnmpTarget target, string? path)
    {
        ArgumentNullException.ThrowIfNull(target);
        target = SnmpAddress.Resolve(target);            // resolve a named target before it sends (idempotent)
        ISnmpExchange transport = path is null ? _transport : EnvironmentExchange?.Invoke(path) ?? _transport;
        if (_codec is TsmCodec tsm)
        {
            SnmpEngine.RequireTsm(target, transport);
            return new SnmpNotificationSender(transport, tsm.ForPeer(), _ids, target, _loggerFactory?.CreateLogger<SnmpNotificationSender>(), _metrics);
        }
        // v1 traps ride the community codec (it writes the RFC 1157 Trap-PDU); a v3 target gets the
        // USM sender when the factory was composed with the v3 pieces (AddSnmpNotificationSender wires them).
        if (target.Version == SnmpVersion.V3)
        {
            if (_salt is null || _engines is null)
                throw new NotSupportedException("this factory was built without the v3 pieces — compose it through AddSnmpNotificationSender, or construct V3SnmpNotificationSender directly");
            // The pipeline owns the retry schedule. The channel renews the v3 envelope on every attempt.
            ISnmpExchange exchange = FathomResilience.Wanted(target)
                ? new ResilientSnmpExchange(transport, FathomResilience.For(FathomResilience.Named(new ResiliencePipelineBuilder(), target), target, logger: _loggerFactory?.CreateLogger<V3SnmpNotificationSender>(), metrics: _metrics))
                : transport;
            return new V3SnmpNotificationSender(exchange, _ids, _salt, _engines, _identity.Value, target, _loggerFactory, metrics: _metrics);
        }
        return new SnmpNotificationSender(transport, _codec, _ids, target, _loggerFactory?.CreateLogger<SnmpNotificationSender>(), _metrics);
    }

    /// <inheritdoc/>
    public SnmpNotificationSenderCollection CreateSenders(IEnumerable<SnmpTarget> targets)
    {
        ArgumentNullException.ThrowIfNull(targets);
        return new SnmpNotificationSenderCollection(targets.Select(Create));
    }
}

/// <summary>
/// The senders of many destinations as one read-only list — the outbound sibling of the channel
/// collection. It IS its senders, so it is inspectable and LINQ-able; build a notification once with
/// <see cref="SnmpNotifications.Trap(Oid)"/>/<see cref="SnmpNotifications.Inform(Oid)"/> and
/// <see cref="SnmpNotificationBuilder.SendAsync(SnmpNotificationSenderCollection, CancellationToken)"/> delivers it to
/// every manager concurrently, reporting which acknowledged (informs) or accepted (traps) it.
/// </summary>
[System.Runtime.CompilerServices.CollectionBuilder(typeof(SnmpNotificationSenderCollection), nameof(SnmpNotificationSenderCollection.Create))]
public sealed class SnmpNotificationSenderCollection : IReadOnlyList<ISnmpNotificationSender>
{
    private readonly IReadOnlyList<ISnmpNotificationSender> _notifiers;

    // ---- IReadOnlyList<ISnmpNotificationSender>: a sender collection reads as its senders ----
    /// <summary>The sender at <paramref name="index"/>.</summary>
    public ISnmpNotificationSender this[int index] => _notifiers[index];
    /// <summary>The number of senders.</summary>
    public int Count => _notifiers.Count;
    /// <summary>Enumerate the senders.</summary>
    public IEnumerator<ISnmpNotificationSender> GetEnumerator() => _notifiers.GetEnumerator();
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>The collection of these senders: what a collection expression <c>[a, b]</c> builds, as the constructor does.</summary>
    /// <param name="items">The elements, in order.</param>
    public static SnmpNotificationSenderCollection Create(ReadOnlySpan<ISnmpNotificationSender> items) => new(items.ToArray());

    /// <summary>Create a collection over the given senders.</summary>
    public SnmpNotificationSenderCollection(IEnumerable<ISnmpNotificationSender> senders)
    {
        ArgumentNullException.ThrowIfNull(senders);
        _notifiers = senders.ToList();
        Targets = [.. _notifiers.Select(n => n.Target)];   // eager and immutable: the sender list is already materialized
    }

    /// <summary>The destinations, one per sender.</summary>
    public IReadOnlyList<SnmpTarget> Targets { get; }
}

/// <summary>
/// A notification — a trap or an inform — as one noun in both directions: built by
/// <see cref="SnmpNotificationBuilder"/> to send, lifted by <see cref="From"/> when received. The identifying
/// <see cref="TrapOid"/> and <see cref="Uptime"/> are the RFC 3416 preamble, kept as properties rather than
/// varbinds; the payload is what it reads as (<see cref="IReadOnlyList{Varbind}"/>) so <c>notification[0]</c>
/// and LINQ work directly — bind it to a MIB for typed access. <see cref="Source"/> is null until it has been
/// received; <see cref="Version"/> is null and <see cref="Community"/> empty until the sending target stamps them
/// (an explicit <see cref="SnmpNotificationBuilder.WithVersion"/>/<see cref="SnmpNotificationBuilder.WithCommunity"/>
/// sets them ahead of time).
/// </summary>
/// <param name="Source">The sender's endpoint once received; null for a notification built to send.</param>
/// <param name="Version">The protocol version it arrived at, or was explicitly built for; null = the sending target decides.</param>
/// <param name="Kind">Trap (<see cref="PduType.TrapV2"/>) or inform (<see cref="PduType.InformRequest"/>).</param>
/// <param name="TrapOid">The notification's identity (<c>snmpTrapOID.0</c>).</param>
/// <param name="Uptime">The sender's <c>sysUpTime.0</c> at the moment of the event.</param>
/// <param name="Varbinds">The payload varbinds — the preamble excluded.</param>
public sealed record SnmpNotification(
    IPEndPoint? Source, SnmpVersion? Version, PduType Kind, Oid TrapOid, TimeSpan Uptime,
    IReadOnlyList<Varbind> Varbinds) : IReadOnlyList<Varbind>
{
    /// <summary>
    /// The v1/v2c community it arrived with, or was explicitly built with, sealed as a target's is: <see cref="ProtectedSecret.Reveal"/>
    /// reads it. Empty = the sending target's (and always empty at v3).
    /// </summary>
    [Secret]
    public ProtectedSecret Community { get; init; }

    /// <summary>The context of the originating scoped PDU or AgentX Notify.</summary>
    public string ContextName { get; init; } = string.Empty;

    /// <summary>
    /// <b>The receive span's context</b>, captured when the datagram was decoded — <c>default</c> when nothing
    /// was listening. A consumer links its own processing span to this rather than parenting to it, because
    /// the receive ends when the datagram is buffered rather than when anyone reads it, so parentage
    /// would claim a single consumer that does not exist.
    /// <para>
    /// It has to live on the notification because the buffer between the socket and the reader severs the
    /// alternative. <see cref="System.Diagnostics.Activity.Current"/> rides on the execution context and flows across
    /// <c>await</c> for free, but the reader is served by a bounded channel and its
    /// <c>await foreach</c> loop runs under whatever activity was current when <em>that loop</em> started —
    /// so by the time a consumer sees this, the receive span is gone and no care at the consumer's end can
    /// recover it. And a link must be supplied at <c>StartActivity</c> (there is no <c>AddLink</c> on
    /// net8.0), so it cannot be looked up afterwards either.
    /// </para>
    /// <para>Excluded from equality and from <c>ToString</c>: two notifications with the same content are the
    /// same notification whether or not a trace was running.</para>
    /// </summary>
    public System.Diagnostics.ActivityContext ReceiveContext { get; init; }

    /// <summary>
    /// <b>When it arrived</b> — stamped once, by the receiver, in <see cref="From"/>, at the moment the
    /// datagram was decoded; <c>default</c> for a notification built to be sent (like <see cref="Source"/>,
    /// which is null until it has been received). This is the instant every sample lifted from it carries
    /// (the sample lift, when it is rebuilt), so a burst that waited in the
    /// reception buffer keeps the times it arrived at rather than the time a consumer caught up — and two
    /// consumers lifting the same notification produce the same sample, not two samples an unbounded lag
    /// apart.
    /// </summary>
    public DateTimeOffset ReceivedAt { get; init; }

    /// <summary>True if this was an acknowledged InformRequest (versus a fire-and-forget trap).</summary>
    public bool IsInform => Kind == PduType.InformRequest;

    // The community a trap ARRIVED with is the real one the device is configured with, and the synthesized
    // record ToString printed it into any log line, exception message, debugger view or diagnostic dump that
    // rendered a notification. SnmpMessage has had this guard since it was written; this record did not, and
    // nothing said so, which is why the rule is now also structural.
    // PrintMembers is the record's own seam for shaping the output, so equality, the type name
    // and the braces stay exactly as the language makes them.
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("Source = ").Append(Source?.ToString() ?? "null")
            .Append(", Version = ").Append(Version?.ToString() ?? "null")
            .Append(", Kind = ").Append(Kind)
            .Append(", TrapOid = ").Append(TrapOid)
            .Append(", Uptime = ").Append(Uptime)
            .Append(", Varbinds = ").Append(Varbinds.Count)
            .Append(", Community = ").Append(Community.IsEmpty ? "null" : "***")
            .Append(", ReceivedAt = ").Append(ReceivedAt);
        return true;
    }

    /// <summary>
    /// Value equality over the varbinds too — see <see cref="Pdu.Equals(Pdu)"/> for why a record needs this
    /// spelled out when one of its properties is a collection.
    /// </summary>
    /// <param name="other">The notification to compare with.</param>
    public bool Equals(SnmpNotification? other)
        => other is not null
           && Equals(Source, other.Source)
           && Version == other.Version
           && ContextName == other.ContextName
           && Community.Equals(other.Community)
           && ReceivedAt == other.ReceivedAt
           && Kind == other.Kind
           && TrapOid.Equals(other.TrapOid)
           && Uptime == other.Uptime
           && Varbinds.SequenceEqual(other.Varbinds);

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Source);
        hash.Add(Version);
        hash.Add(ContextName, StringComparer.Ordinal);
        hash.Add(Community);
        hash.Add(ReceivedAt);
        hash.Add(Kind);
        hash.Add(TrapOid);
        hash.Add(Uptime);
        foreach (Varbind varbind in Varbinds) hash.Add(varbind);
        return hash.ToHashCode();
    }

    /// <summary>
    /// Lift an incoming trap/inform message into a typed notification, stamped with the instant it arrived.
    /// <b>This is the one place reception time is read</b> — everything downstream carries
    /// <see cref="ReceivedAt"/> rather than reading a clock of its own.
    /// </summary>
    /// <param name="message">The decoded trap or inform.</param>
    /// <param name="source">The sender's endpoint (the ephemeral port it sent from, not its agent port).</param>
    /// <param name="timeProvider">The clock to stamp <see cref="ReceivedAt"/> from (default <see cref="TimeProvider.System"/>) — the receiver passes the one it was composed with, so a test clock reaches the trap path.</param>
    /// <exception cref="SnmpProtocolException">The message binds <c>sysUpTime.0</c> to something other than TimeTicks.</exception>
    public static SnmpNotification From(SnmpMessage message, IPEndPoint source, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(message);
        IReadOnlyList<Varbind> all = message.Pdu.Varbinds;
        TimeSpan uptime = default;
        Oid trapOid = default;
        var payload = new List<Varbind>(all.Count);
        // RFC 3416 §4.2.6: the preamble is the FIRST binding (sysUpTime.0) and the SECOND (snmpTrapOID.0), by
        // position. The same names later in the list are the sender's payload -- a notification reporting
        // another device's uptime -- and stay there.
        if (all.Count < 2 || all[0].Oid != SnmpNotifications.SysUpTime0 || all[1].Oid != SnmpNotifications.SnmpTrapOid0
            || all[1].Value.Type != SmiType.ObjectIdentifier)
            throw new SnmpProtocolException("a notification must begin with sysUpTime.0 and snmpTrapOID.0 (RFC 3416 §4.2.6)");
        uptime = UptimeOf(all[0].Value);
        trapOid = all[1].Value.AsOid();
        for (int at = 2; at < all.Count; at++) payload.Add(all[at]);
        return new SnmpNotification(source, message.Version, message.Pdu.Type, trapOid, uptime, payload)
        {
            Community = message.Version == SnmpVersion.V3 ? ProtectedSecret.None : message.Community,   // v3 carries no community
            ReceivedAt = (timeProvider ?? TimeProvider.System).GetUtcNow(),
            // Captured here, at the one place a notification is decoded, because this is the last moment the
            // receive span is ambient — a bounded channel per reader stands between here and every consumer.
            ReceiveContext = System.Diagnostics.Activity.Current?.Context ?? default,
        };
    }

    /// <summary>
    /// What a sender bound to <c>sysUpTime.0</c>, as the duration it is. SNMPv2-MIB gives the object one
    /// syntax, TimeTicks, and RFC 3416 §4.2.6 puts it first in every notification, so a binding of any other
    /// type is a malformed notification and is refused as one. Read as a number whatever its type, INTEGER −1
    /// or a Counter64 is a duration no <see cref="TimeSpan"/> holds, and that arithmetic fault is not among
    /// the things a receive loop expects of a datagram.
    /// </summary>
    private static TimeSpan UptimeOf(SnmpValue bound)
        => bound.Type is SmiType.TimeTicks
            ? ((TimeTicks)bound).ToTimeSpan()
            : throw new SnmpProtocolException($"the notification binds sysUpTime.0 to {bound.Type}; its syntax is TimeTicks (RFC 3416 §4.2.6)");

    /// <summary>
    /// The wire form: the RFC 3416 preamble (<c>sysUpTime.0</c>, then <c>snmpTrapOID.0</c>) followed by the
    /// payload, as one <see cref="SnmpMessage"/> stamped with the <paramref name="version"/>,
    /// <paramref name="community"/> and <paramref name="requestId"/> the sender decided — the message exists
    /// only for the codec, so this is the one place it is built.
    /// </summary>
    public SnmpMessage ToMessage(SnmpVersion version, string community, int requestId = 0)
    {
        var vars = new List<Varbind>(Varbinds.Count + 2)
        {
            new(SnmpNotifications.SysUpTime0, SnmpValue.TimeTicks(TimeTicks.FromTimeSpan(Uptime).Ticks)),
            new(SnmpNotifications.SnmpTrapOid0, SnmpValue.ObjectIdentifier(TrapOid)),
        };
        vars.AddRange(Varbinds);
        return new SnmpMessage
        {
            Version = version,
            Community = community ?? throw new ArgumentNullException(nameof(community)),
            Pdu = new Pdu { Type = Kind, RequestId = requestId, Varbinds = vars },
        };
    }

    /// <inheritdoc/>
    public int Count => Varbinds.Count;
    /// <inheritdoc/>
    public Varbind this[int index] => Varbinds[index];
    /// <inheritdoc/>
    public IEnumerator<Varbind> GetEnumerator() => Varbinds.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
