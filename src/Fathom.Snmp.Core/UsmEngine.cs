// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Concurrent;
using System.Collections.Frozen;
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// The agent-side USM engine (RFC 3414): the authoritative side of SNMPv3. It answers engine-ID discovery with
/// a Report, authenticates and (where configured) decrypts incoming requests against a user table localized to
/// its own engine ID, hands the inner scoped PDU to an <see cref="ISnmpAgent"/>, and re-encodes the response
/// under the same user's credentials. It is the mirror of the client's <c>V3SnmpChannel</c>: same
/// <see cref="V3Codec"/>, same key localization, opposite role. Compose it into a listener to make any
/// <see cref="ISnmpAgent"/> speak v3.
/// </summary>
public sealed class UsmEngine
{
    private const int TimeWindowSeconds = 150; // RFC 3414 §3.2 (7): the authoritative timeliness window.
    // RFC 3412 §6.2: msgMaxSize is at least 484 — the RFC 3417 §3.1 floor every SNMP entity must accept.
    // A smaller advertised value is not a budget, it is a malformed field, and honoring it would make every
    // answer tooBig; clamp rather than drop, since the message is otherwise sound.
    private const int MinMessageSize = 484;
    private const int MaxMessageSize = 65507;

    // The identity is held whole, because its clock comes with it: snmpEngineTime is the engine's (RFC 3414
    // §2.2), and this engine is one of the things that speak under the identity, beside every sender of its
    // traps. Each reads the identity's count; none keeps one of its own.
    private readonly SnmpEngineIdentity _identity;
    private readonly byte[] _engineId;
    private readonly ISaltSource _salt;
    private readonly IUsmUserStore _store;
    // §3: the injectable clock is TimeProvider, never Stopwatch inline. It is load-bearing here rather than
    // stylistic — a remote engine's snmpEngineTime IS the RFC 3414 §3.2(7) replay window, and a window whose
    // clock cannot be moved can only be tested far from its edges, which is where a timeliness bug would live.
    // This one times what the engine learns of OTHER engines' clocks; its own time is the identity's.
    private readonly TimeProvider _time;
    private readonly System.Threading.Lock _refreshGate = new();
    // One volatile, immutable snapshot — users and their localized credentials swap as a PAIR. Two separate
    // fields would tear under rotation: a reader could see the new user set with the old keys (or vice versa).
    private volatile Snapshot _current = Snapshot.Empty;
    // The usmStats group as its collection (RFC 3414 §5): a counter per instance OID, incremented where the
    // Report is built so the value on the wire is the value of the counter — ConcurrentDictionary.AddOrUpdate
    // is the BCL's atomic read-modify-write over a keyed table, and there is nothing to hand-roll around it.
    private readonly ConcurrentDictionary<Oid, long> _stats = new();

    // What this engine has learned of each remote authoritative engine's clock (RFC 3414 §2.3, the
    // non-authoritative side's snmpEngineBoots/snmpEngineTime/latestReceivedEngineTime), keyed by engine ID.
    // Written only from an AUTHENTICATED trap, so it grows with engines that hold a user's key, not with
    // whatever engine IDs a forger can type.
    private readonly ConcurrentDictionary<string, RemoteClock> _remoteClocks = new(StringComparer.Ordinal);

    private sealed record RemoteClock(int Boots, int Time, long ReceivedAt, int LatestReceivedTime);

    private sealed record Snapshot(
        IReadOnlyDictionary<string, UsmUser>? Source,
        FrozenDictionary<string, UsmUser> Users,
        FrozenDictionary<string, UsmCredentials> Credentials)
    {
        // A user's expanded keys (Ku), on first need: only a trap receiver needs them, and it needs them for
        // every sender's engine. Per snapshot, so a rotated store re-expands; bounded by the user count.
        public ConcurrentDictionary<string, UsmUserKeys> Keys { get; } = new(StringComparer.Ordinal);

        public static readonly Snapshot Empty = new(
            null,
            FrozenDictionary<string, UsmUser>.Empty,
            FrozenDictionary<string, UsmCredentials>.Empty);
    }

    /// <summary>
    /// <b>The engine's identity is one thing.</b> An engine ID and its boot counter are a single fact about
    /// this engine — RFC 3414 §2.2 makes replay protection depend on the pair moving together — so they are
    /// taken together and cannot be separated by a caller.
    /// </summary>
    /// <remarks>
    /// The previous shape took <c>byte[] engineId</c> and an <c>engineBoots</c> defaulting to 0, and the one
    /// caller that had a persisted counter passed a literal <c>1</c> beside it, discarding the count it had
    /// just incremented on disk. Requiring the record makes that mistake unspellable.
    /// </remarks>
    /// <param name="identity">
    /// The engine's id and boot count, as persisted, and the clock its snmpEngineTime is counted on: the
    /// identity's own <see cref="SnmpEngineIdentity.Time"/>, which every sender of this engine's traps tells too.
    /// </param>
    /// <param name="store">The credential store.</param>
    /// <param name="salt">The salt source, or the default.</param>
    /// <param name="timeProvider">The clock this engine times other engines' clocks on (a trap sender's, as it learns it); the identity's if null.</param>
    public UsmEngine(SnmpEngineIdentity identity, IUsmUserStore store, ISaltSource? salt = null, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(store);
        _identity = identity;
        _engineId = identity.EngineId.ToArray();
        _time = timeProvider ?? identity.TimeProvider;
        _salt = salt ?? new CounterSaltSource();
        _store = store;
        EnsureCurrent();
    }

    /// <summary>
    /// Create a USM engine authoritative for <paramref name="engineId"/>, serving the users from
    /// <paramref name="store"/> (inline, a kernel keyring, a systemd credential, …). The store is re-read whenever
    /// it hands back a new snapshot — so a caching/refreshing store (see <c>.Cached(ttl)</c>) lets key rotations
    /// take effect without a restart; localization is redone only for the changed snapshot.
    /// </summary>
    /// <param name="engineId">This agent's authoritative engine ID (5–32 bytes).</param>
    /// <param name="store">The source of USM users.</param>
    /// <param name="engineBoots">The engine boot counter (persist and increment across restarts in production).</param>
    /// <param name="salt">The privacy-salt source; a counter source is created if null.</param>
    /// <param name="timeProvider">The clock this engine's snmpEngineTime advances on; the system clock if null.</param>
    internal UsmEngine(byte[] engineId, IUsmUserStore store, int engineBoots = 0, ISaltSource? salt = null, TimeProvider? timeProvider = null)
        : this(SnmpEngineIdentity.FromEngineId(engineId, engineBoots, timeProvider), store, salt, timeProvider) { }

    /// <summary>Create a USM engine over a fixed user list.</summary>
    public UsmEngine(byte[] engineId, IEnumerable<UsmUser> users, int engineBoots = 0, ISaltSource? salt = null, TimeProvider? timeProvider = null)
        : this(engineId, new InMemoryUsmUserStore(users ?? throw new ArgumentNullException(nameof(users))), engineBoots, salt, timeProvider) { }

    // Rebuild the name index + localized credentials only when the store hands back a new snapshot (reference).
    // A caching store returns the same reference until its TTL lapses, so this is a cheap check on the hot path.
    private Snapshot EnsureCurrent()
    {
        IReadOnlyDictionary<string, UsmUser> source = _store.GetUsers();  // already the usmUserTable shape
        Snapshot snapshot = _current;
        if (ReferenceEquals(source, snapshot.Source)) return snapshot;
        lock (_refreshGate)
        {
            snapshot = _current;
            if (ReferenceEquals(source, snapshot.Source)) return snapshot;
            var rebuilt = new Snapshot(
                source,
                source.ToFrozenDictionary(StringComparer.Ordinal),
                source.Values.ToDictionary(u => u.UserName, u => Localize(u, _engineId), StringComparer.Ordinal)
                    .ToFrozenDictionary(StringComparer.Ordinal));
            _current = rebuilt; // one volatile write publishes the coherent pair
            return rebuilt;
        }
    }

    /// <summary>This engine's authoritative ID.</summary>
    public IReadOnlyList<byte> EngineId => _engineId;

    /// <summary>
    /// snmpEngineTime (RFC 3414 §2.2) — seconds since this engine started, and half of the replay window a
    /// manager is judged against. Public because the other half of diagnosing "outside the time window" is
    /// knowing what the agent thinks the time is. It is the identity's count, so it is also the time every
    /// trap sent under this identity carries.
    /// </summary>
    public int EngineTime => _identity.Time;

    /// <summary>
    /// snmpEngineBoots (RFC 3414 §2.2) — how many times this engine has started since its ID was assigned.
    /// A manager reads it to tell a legitimate restart from a replay, so an operator needs to be able to see
    /// whether it is actually advancing. If it reads the same after a restart, see
    /// <see cref="SnmpEngineIdentity"/>.
    /// </summary>
    public int EngineBoots => _identity.Boots;

    /// <summary>
    /// The usmStats group (RFC 3414 §5) as this engine has counted it, keyed by instance OID
    /// (<c>1.3.6.1.6.3.15.1.1.N.0</c>): how many requests drew each Report. The value a Report carries is the
    /// counter's value at the moment it was built, so a manager's diagnostic and an operator's read agree.
    /// A counter that has never fired has no row.
    /// </summary>
    public IReadOnlyDictionary<Oid, long> Stats => _stats;

    /// <summary>
    /// Process one inbound v3 datagram: returns the response datagram, or null to send nothing (undecodable,
    /// unauthenticated, or a dropped request). Engine-ID discovery is answered with a Report automatically.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Every refusal RFC 3414 §3.2 prescribes is counted and, where RFC 3412 §7 lets the PDU earn one, reported:
    /// unknown engine ID, unknown user, unsupported level, <b>wrong digest</b>, not in time window, decryption
    /// error. The wrong-digest Report was once withheld as an "oracle"; it is not one — it goes out
    /// unauthenticated, says only what <c>usmStatsUnknownUserNames</c> already says (the user exists), and
    /// without it a manager with a wrong passphrase saw a timeout indistinguishable from a dead agent.
    /// </para>
    /// <para>
    /// <b>A user is served at the level it was provisioned for, never below it.</b> USM itself would serve an
    /// authPriv user's authNoPriv request; RFC 3415 is where the floor lives (<c>vacmAccessSecurityLevel</c>),
    /// and a request beneath it has no access entry, which RFC 3413 §3.2(5) answers with
    /// <c>authorizationError(16)</c>, index 0. That is the answer here, signed at the request's own level and
    /// carrying no data, so what an operator configured as encrypted never crosses the wire in the clear.
    /// </para>
    /// </remarks>
    // The agent arrives per call, not per constructor, DELIBERATELY (census-audit considered): the listener
    // owns the one agent and passes it to both the v1/v2c path and here — binding a second agent reference
    // into the USM engine would let the two planes diverge on a misconfiguration.
    public async Task<byte[]?> ProcessAsync(ReadOnlyMemory<byte> datagram, ISnmpAgent agent, CancellationToken cancellationToken = default)
        => (await ReceiveAsync(datagram, agent, sendersEngines: false, cancellationToken: cancellationToken).ConfigureAwait(false)).Answer;

    /// <summary>What one inbound v3 datagram came to: the bytes to send back, if any, and why it was refused, if it was.</summary>
    /// <param name="Answer">The response, the inform's acknowledgement or the Report to send; null to send nothing.</param>
    /// <param name="Refusal">Why the message went no further than USM (a usmStats counter's name, or the level floor); null when it reached the application — or was engine discovery, which is not a refusal but the protocol's first step.</param>
    internal readonly record struct UsmOutcome(byte[]? Answer, string? Refusal);

    /// <summary>
    /// <see cref="ProcessAsync"/>, and the notification receiver's form of it: with <paramref name="sendersEngines"/>
    /// the engine also takes <b>traps</b> under the sender's authoritative engine (RFC 3412 §6.4) — the keys
    /// localized from each user's expanded keys to the engine ID the datagram names, its timeliness judged
    /// against what has been learned of that engine's clock (RFC 3414 §3.2 step 7b) — and reports why a
    /// message was refused, so the receiver can say so.
    /// </summary>
    // CA1031: RFC 3414 §3.2 steps 1-2 — a datagram that does not parse as a USM message is dropped with no
    // Report (a Report would be an oracle); the engine has no logger by design, and its caller logs what it
    // drops (the listener 1303 / 1500, the notification receiver 1506).
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "A datagram that does not decode as a USM message is dropped with no Report by design (RFC 3414 §3.2; answering would be an oracle); the caller logs every refusal.")]
    internal async Task<UsmOutcome> ReceiveAsync(ReadOnlyMemory<byte> datagram, ISnmpAgent agent, bool sendersEngines, int transportLimit = MaxMessageSize, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(agent);
        Snapshot snapshot = EnsureCurrent(); // pick up a refreshed store snapshot (rotations); coherent user+key pair

        V3Message request;
        bool authenticated;
        try { request = V3Codec.Decode(datagram, (engineId, name) => Credentials(snapshot, engineId.Span, name, sendersEngines), out authenticated, out _); }
        catch (Exception) { return new(null, Undecodable); } // undecodable / auth-splice failure / illegal flag combination / not USM: dropped, no Report

        // A message under another engine's authority is a trap from that engine, when this engine takes them;
        // anything else under a foreign or empty engine ID is step 3's: discovery, or a stale manager.
        if (sendersEngines && request.Security.EngineId.Length > 0 && !request.Security.EngineId.Span.SequenceEqual(_engineId)
            && (request.ScopedPdu?.Pdu.Type is PduType.TrapV2 || (request.ScopedPdu is null && !request.Reportable)))
            return await TrapAsync(request, authenticated, snapshot, agent, cancellationToken).ConfigureAwait(false);

        // RFC 3414 §3.2, in the RFC's own step order, because each step's Report says something the next
        // one would misname. Steps 3-4, each with its own counter: an empty or WRONG authoritative engine ID
        // draws usmStatsUnknownEngineIDs (discovery / stale manager); a matching engine ID with an unknown
        // user name draws usmStatsUnknownUserNames. Both Reports are unauthenticated (no shared key yet),
        // and every Report is gated on the sender having ASKED for one — see Reportable below.
        if (request.Security.EngineId.Length == 0 || !request.Security.EngineId.Span.SequenceEqual(_engineId))
        {
            UsmOutcome refused = Refuse(request, UsmStats.UnknownEngineIds, signer: null);
            // Discovery (an empty engine ID) is the protocol's first step, not a refusal worth saying.
            return request.Security.EngineId.Length == 0 ? refused with { Refusal = null } : refused;
        }
        if (!snapshot.Users.TryGetValue(request.Security.UserName, out UsmUser? user))
            return Refuse(request, UsmStats.UnknownUserNames, signer: null);

        // Step 5: the securityLevel the msgFlags ask for must be one the user is provisioned for. An
        // auth-flagged message for a noAuth user has NO key to verify under, so "not authenticated" is not a
        // failure of the digest — it is a level the engine cannot provide, and serving it at noAuthNoPriv
        // (what happened before this step existed) would quietly downgrade what the manager asked for.
        if (!Supports(user, request.SecurityLevel))
            return Refuse(request, UsmStats.UnsupportedSecLevels, signer: null);

        // Step 6: a message that claims authentication must actually authenticate. Counted and reported
        // (usmStatsWrongDigests) — unauthenticated, since the sender proved no key, and never the step-7 clock,
        // which is signed. An authPriv message whose digest failed was never decrypted, so its class is
        // unknown and Reportable falls back to the flag, as RFC 3412 §7 preamble (a) requires.
        if (request.SecurityLevel != SnmpSecurityLevel.NoAuthNoPriv && !authenticated)
            return Refuse(request, UsmStats.WrongDigests, signer: null);

        // Step 7 timeliness: an authenticated request is replay-protected only if its (boots, time) are
        // within the window of our authoritative clock. Outside it → not timely; answer an AUTHENTICATED
        // usmStatsNotInTimeWindows Report so the manager resynchronizes, never the data.
        if (authenticated && !IsTimely(request.Security))
        {
            UsmOutcome refused = Refuse(request, UsmStats.NotInTimeWindows, signer: snapshot.Credentials[user.UserName]);
            // Time synchronization (boots and time both zero: RFC 3414 §4's second discovery step) is the protocol
            // asking our clock, as discovery asks our engine ID; a clock that is wrong is the refusal worth saying.
            return request.Security is { EngineBoots: 0, EngineTime: 0 } ? refused with { Refusal = null } : refused;
        }

        // Step 8: the payload was encrypted under a key this engine holds, by a sender whose MAC verified,
        // and still did not open (wrong privacy passphrase, a mangled salt, ciphertext of the wrong shape).
        // The codec never opens ciphertext before step 6, so by here an absent scoped PDU means exactly that.
        if (request.ScopedPdu is not { } scoped)
            return Refuse(request, UsmStats.DecryptionErrors, signer: null);

        // The floor (see remarks): below the user's provisioned level is refused, not served downgraded. Only a
        // request earns the refusal; anything else is dropped, as the agent drops it (RFC 3416 §4.2.4).
        if (request.SecurityLevel < Provisioned(user))
            return new(
                scoped.Pdu.Type is not (PduType.GetRequest or PduType.GetNextRequest or PduType.GetBulkRequest or PduType.SetRequest)
                    ? null
                    : Answer(request, user, snapshot, scoped, scoped.Pdu with
                    {
                        Type = PduType.Response,
                        Status = SnmpErrorStatus.AuthorizationError,
                        ErrorIndex = 0,
                    }),
                BelowLevel);

        // RFC 3414 §5: a SET of usmUserTable changes keys that are the engine's, but whether this requester may
        // write them is not the engine's to say (RFC 3415 §3.2 asks for every SET binding). So the change is lent to
        // the responder in the context and applied by it, behind the floor, the view and the grants; a responder
        // that is not an SnmpAgent answers the SET as it answers any other. The answer is signed with the keys the
        // request came under; the new keys are in force from the next message.
        if (scoped.Pdu.Type is PduType.GetRequest or PduType.GetNextRequest or PduType.GetBulkRequest or PduType.SetRequest
            && !scoped.ContextEngineId.Span.SequenceEqual(_engineId)
            && !scoped.ContextEngineId.Span.SequenceEqual(TsmCodec.LocalEngineId.Span))
            return new(null, "unknown context engine");

        SnmpRequestContext context = Context(request, user, scoped, transportLimit) with
        {
            LocalEngine = _identity,
            EngineMaxSize = transportLimit,
            UsmKeyChange = set => ChangeKeys(user, snapshot, set),
        };

        // The snmpEngine group (RFC 3411 §5) is this engine's to answer where the agent has none: it is how a manager
        // discovers the context engine (RFC 5343), and every value in it is already in this engine's message headers.
        SnmpMessage? response = await agent.HandleAsync(Inner(scoped), context, cancellationToken).ConfigureAwait(false);
        return new(response is null ? null : Answer(request, user, snapshot, scoped, response.Pdu), null);
    }

    /// <summary>
    /// <b>A user changes its own keys</b> (RFC 3414 §5): a SET of <c>usmUserOwnAuthKeyChange</c> and
    /// <c>usmUserOwnPrivKeyChange</c> in the requester's own row, each a <c>KeyChange</c> under the key in force,
    /// committed together or not at all. Another user's row is <c>noAccess</c>, and so are the non-own columns, whose
    /// writer this engine has no access control to judge; a row at another engine is <c>noCreation</c>, and anything
    /// else in the PDU <c>notWritable</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The change holds for this engine's life, or until its store hands back a new snapshot, whose keys then win:
    /// a change made over SNMP is not written back to the store.
    /// </para>
    /// <para>
    /// Reached only through the responder (<see cref="SnmpRequestContext.UsmKeyChange"/>), which has asked the
    /// requester's write view about every instance first.
    /// </para>
    /// </remarks>
    private Pdu ChangeKeys(UsmUser requester, Snapshot snapshot, Pdu set)
    {
        UsmCredentials held = snapshot.Credentials[requester.UserName];
        byte[]? auth = null, priv = null;
        for (int i = 0; i < set.Varbinds.Count; i++)
        {
            Varbind binding = set.Varbinds[i];
            if (!UsmKeyChange.TryParseInstance(binding.Oid, out uint column, out byte[] engineId, out string name)
                || column is not (6 or 7 or 9 or 10))
                return Refused(SnmpErrorStatus.NotWritable, i);
            if (column is 6 or 9 || !string.Equals(name, requester.UserName, StringComparison.Ordinal))
                return Refused(SnmpErrorStatus.NoAccess, i);
            if (!engineId.AsSpan().SequenceEqual(_engineId))
                return Refused(SnmpErrorStatus.NoCreation, i);
            if (binding.Value.Type is not SmiType.OctetString)
                return Refused(SnmpErrorStatus.WrongType, i);

            bool privacy = column is 10;
            ReadOnlySpan<byte> key = (privacy ? held.PrivKey : held.AuthKey).Span;
            if (key.IsEmpty) return Refused(SnmpErrorStatus.InconsistentValue, i);   // a key the user was never given
            byte[]? changed = UsmKeyChange.Decode(held.Auth, key, binding.Value.AsBytes());
            if (changed is null) return Refused(SnmpErrorStatus.WrongLength, i);
            if (privacy) priv = changed; else auth = changed;
        }

        lock (_refreshGate)
        {
            Snapshot current = _current;
            if (!current.Credentials.TryGetValue(requester.UserName, out UsmCredentials? now) || !ReferenceEquals(now, held))
                return Refused(SnmpErrorStatus.ResourceUnavailable, 0);
            var credentials = current.Credentials.ToDictionary(StringComparer.Ordinal);
            credentials[requester.UserName] = now with { AuthKey = auth ?? now.AuthKey, PrivKey = priv ?? now.PrivKey };
            _current = current with { Credentials = credentials.ToFrozenDictionary(StringComparer.Ordinal) };
        }

        return set with { Type = PduType.Response, ErrorStatus = 0, ErrorIndex = 0 };

        Pdu Refused(SnmpErrorStatus status, int index)
            => set with { Type = PduType.Response, Status = status, ErrorIndex = index + 1 };
    }

    /// <summary>The refusal said when a message is below the level its user was provisioned for — no usmStats counter names it.</summary>
    internal const string BelowLevel = "below the user's provisioned security level";

    /// <summary>The refusal said when a datagram does not decode as a USM message.</summary>
    internal const string Undecodable = "not a USM message this engine can decode";

    /// <summary>Step 5: whether a user is provisioned for the level a message's flags ask for.</summary>
    private static bool Supports(UsmUser user, SnmpSecurityLevel level)
        => !((level != SnmpSecurityLevel.NoAuthNoPriv && user.Auth == AuthProtocol.None)
             || (level == SnmpSecurityLevel.AuthPriv && user.Priv == PrivProtocol.None));

    /// <summary>The scoped PDU as the application sees it: the principal is the USM user, never a community.</summary>
    private static SnmpMessage Inner(ScopedPdu scoped) => new() { Version = SnmpVersion.V3, Community = string.Empty, Pdu = scoped.Pdu };

    /// <summary>
    /// The RFC 3412 processPdu facts: the PRINCIPAL is the USM user name (never smuggled through Community),
    /// the context comes from the wire's scoped PDU, and the response budget is the sender's negotiated
    /// msgMaxSize — clamped to RFC 3412 §6.2's floor. An unauthenticated message's msgMaxSize is the requester's say
    /// alone, and its source can be forged, so a noAuthNoPriv answer is held to one MTU
    /// (<see cref="SnmpRequestContext.RecommendedMaxResponseSize"/>), exactly as a community's is: a GETBULK sent under
    /// a spoofed address must not become a datagram forty times its size at someone else's.
    /// </summary>
    private static SnmpRequestContext Context(V3Message request, UsmUser user, ScopedPdu scoped, int transportLimit = MaxMessageSize) => new()
    {
        SecurityModel = 3,
        SecurityName = user.UserName,
        // RFC 3411/3412: securityLevel is a property of the RECEIVED message (msgFlags), never of the
        // user's configuration. Steps 5, 6 and 8 and the floor have made the flags and the facts agree, so
        // the flags are the level.
        SecurityLevel = request.SecurityLevel,
        ContextEngineId = scoped.ContextEngineId,
        ContextName = scoped.ContextName,
        MaxResponseSize = SnmpResponseBudget.Bindings(request, user, scoped, Math.Clamp(
            request.MaxSize,
            MinMessageSize,
            transportLimit == MaxMessageSize && request.SecurityLevel is SnmpSecurityLevel.NoAuthNoPriv ? SnmpRequestContext.RecommendedMaxResponseSize : transportLimit)),
    };

    /// <summary>
    /// The decoder's key lookup: this engine's own localized credentials for a message under its authority;
    /// for a trap under a sender's (when this engine takes them), the user's expanded keys localized to that
    /// sender's engine ID — a couple of hashes, so a flood of forged engine IDs never buys the 1 MB expansion.
    /// </summary>
    private UsmCredentials? Credentials(Snapshot snapshot, ReadOnlySpan<byte> engineId, string userName, bool sendersEngines)
    {
        if (engineId.SequenceEqual(_engineId)) return snapshot.Credentials.GetValueOrDefault(userName);
        if (!sendersEngines || engineId.IsEmpty || !snapshot.Users.TryGetValue(userName, out UsmUser? user)) return null;
        return snapshot.Keys.GetOrAdd(userName, static (_, u) => u.ExpandKeys(), user).Localize(engineId);
    }

    /// <summary>
    /// <b>A trap, under its sender's authority</b> (RFC 3412 §6.4; RFC 3414 §3.2 as the non-authoritative
    /// side runs it). The steps and counters are the authoritative path's; what differs is whose clock
    /// judges step 7 — the sender's, as this engine has learned it — and that no Report is ever owed, since a
    /// trap is Unconfirmed Class. A trap below its user's provisioned level is not accepted either: what an
    /// operator configured as encrypted is not taken in clear.
    /// </summary>
    private async Task<UsmOutcome> TrapAsync(V3Message request, bool authenticated, Snapshot snapshot, ISnmpAgent agent, CancellationToken cancellationToken)
    {
        if (!snapshot.Users.TryGetValue(request.Security.UserName, out UsmUser? user))
            return Refuse(request, UsmStats.UnknownUserNames, signer: null);
        if (!Supports(user, request.SecurityLevel))
            return Refuse(request, UsmStats.UnsupportedSecLevels, signer: null);
        if (request.SecurityLevel != SnmpSecurityLevel.NoAuthNoPriv && !authenticated)
            return Refuse(request, UsmStats.WrongDigests, signer: null);
        if (authenticated && !LearnRemoteClock(request.Security))
            return Refuse(request, UsmStats.NotInTimeWindows, signer: null);
        if (request.ScopedPdu is not { } scoped)
            return Refuse(request, UsmStats.DecryptionErrors, signer: null);
        if (request.SecurityLevel < Provisioned(user))
            return new(null, BelowLevel);

        // The application decides what a trap is to it; a receiver takes it, an agent drops it.
        await agent.HandleAsync(Inner(scoped), Context(request, user, scoped), cancellationToken).ConfigureAwait(false);
        return new(null, null);
    }

    /// <summary>
    /// RFC 3414 §3.2 step 7b, the non-authoritative timeliness check, and §2.3's learning: a trap is outside
    /// the window when the sender's boots are below what was last seen of it, or equal and its time more than
    /// 150 seconds behind the clock this engine keeps for it. An authenticated trap that is newer advances
    /// that clock. The first trap from an engine teaches it.
    /// </summary>
    /// <returns>Whether the message is timely.</returns>
    private bool LearnRemoteClock(UsmSecurityParameters security)
    {
        string engine = Convert.ToHexString(security.EngineId.Span);
        long now = _time.GetTimestamp();
        while (true)
        {
            if (!_remoteClocks.TryGetValue(engine, out RemoteClock? known))
            {
                if (_remoteClocks.TryAdd(engine, new RemoteClock(security.EngineBoots, security.EngineTime, now, security.EngineTime))) return true;
                continue;
            }

            long localTime = known.Time + (long)_time.GetElapsedTime(known.ReceivedAt, now).TotalSeconds;
            if (known.Boots == int.MaxValue
                || security.EngineBoots < known.Boots
                || (security.EngineBoots == known.Boots && security.EngineTime < localTime - TimeWindowSeconds))
                return false;

            bool newer = security.EngineBoots > known.Boots
                || (security.EngineBoots == known.Boots && security.EngineTime > known.LatestReceivedTime);
            if (!newer || _remoteClocks.TryUpdate(engine, new RemoteClock(security.EngineBoots, security.EngineTime, now, security.EngineTime), known))
                return true;
        }
    }

    /// <summary>The level a user is provisioned for: its floor, and (step 5) its ceiling.</summary>
    private static SnmpSecurityLevel Provisioned(UsmUser user)
        => user.Auth == AuthProtocol.None ? SnmpSecurityLevel.NoAuthNoPriv
         : user.Priv == PrivProtocol.None ? SnmpSecurityLevel.AuthNoPriv
         : SnmpSecurityLevel.AuthPriv;

    /// <summary>Encode a response to <paramref name="request"/> under its user, at the request's own level.</summary>
    private byte[] Answer(V3Message request, UsmUser user, Snapshot snapshot, ScopedPdu scoped, Pdu pdu)
    {
        var clock = _identity.ReadClock();
        var reply = new V3Message
        {
            MessageId = request.MessageId,
            Reportable = false,
            Security = new UsmSecurityParameters
            {
                EngineId = _engineId,
                EngineBoots = clock.Boots,
                EngineTime = clock.Time,
                UserName = user.UserName,
            },
            // Echo the request's context (RFC 3412 §7.1 step 3: prepareResponseMsg takes contextEngineID and
            // contextName from the request's state reference) rather than substituting this engine's. A manager
            // matches the two, and one that names its own engine as the context — Net-SNMP's snmpinform does,
            // since an inform's context is the sender's — drops a response that names ours, and times out.
            ScopedPdu = new ScopedPdu
            {
                ContextEngineId = scoped.ContextEngineId.IsEmpty ? _engineId : scoped.ContextEngineId,
                ContextName = scoped.ContextName,
                Pdu = pdu,
            },
        };

        // RFC 3412 §7.1(b) / RFC 3414 §3.1: a response is generated at the securityLevel of the REQUEST, not of
        // the user's provisioning. Encoding with the user's full credentials once sent an encrypted answer to
        // an authNoPriv session that held no privacy key to open it; and the floor's refusal of an
        // unauthenticated request must go out unauthenticated, since its sender proved no key.
        UsmCredentials credentials = snapshot.Credentials[user.UserName];
        if (request.SecurityLevel != SnmpSecurityLevel.AuthPriv) credentials = credentials with { Priv = PrivProtocol.None, PrivKey = Array.Empty<byte>() };
        if (request.SecurityLevel == SnmpSecurityLevel.NoAuthNoPriv) credentials = credentials with { Auth = AuthProtocol.None, AuthKey = Array.Empty<byte>() };

        Span<byte> salt = stackalloc byte[8];
        _salt.NextBytes(salt);
        return V3Codec.Encode(reply, credentials, salt);
    }

    // RFC 3412 §7.1.3(b): a Report is generated ONLY when the received message's reportableFlag is set.
    // The flag is how a sender says it does not want one — and every Report this engine emits carries
    // Reportable = false, so an engine that ignores the flag will answer another engine's Report with a
    // Report of its own, and the two trade them for as long as both are up.
    /// <summary>
    /// Whether a Report may be generated for <paramref name="request"/> — RFC 3412 §7 preamble (a).
    /// </summary>
    /// <remarks>
    /// The <em>class</em> decides, not the wire bit. A Report MUST NOT be generated "unless the PDU causing
    /// generation of the Report PDU can be determined to be a member of the Confirmed Class, **or** the
    /// reportableFlag is set to one **and the PDU class cannot be determined**". §6.4 states both halves as
    /// MUSTs: a request-type PDU with the flag clear is processed "as though the reportableFlag had been set
    /// to one", and an Unconfirmed-Class PDU with it set as though it had been set to zero.
    /// <para>
    /// Gating on the flag alone broke it both ways — a GetRequest with the bit clear got silence where a
    /// Report is required, and an inbound Report with the bit set drew one back, which is the ping-pong the
    /// surrounding comment exists to prevent.
    /// </para>
    /// </remarks>
    /// <param name="request">The inbound message.</param>
    private static bool Reportable(V3Message request) => request.ScopedPdu?.Pdu.Type switch
    {
        // Confirmed Class (RFC 3411 §3.1.2): the flag is advisory and the class is decisive.
        PduType.GetRequest or PduType.GetNextRequest or PduType.GetBulkRequest
            or PduType.SetRequest or PduType.InformRequest => true,

        // Unconfirmed Class -- a Report or a Trap never earns one, whatever the flag says.
        PduType.Report or PduType.Response or PduType.TrapV2 => false,

        // The class could not be determined (an undecryptable payload): now, and only now, the flag speaks.
        _ => request.Reportable,
    };

    /// <summary>
    /// Refuse a message: count the reason, then report it if the PDU's class earns a Report.
    /// </summary>
    /// <remarks>
    /// Two obligations, and only one is gated. RFC 3414 §3.2 steps 3, 4, 5, 7 and 8 each say the counter
    /// <b>is incremented</b> and an error indication returned — unconditionally; RFC 3412 §7.1.3(b) gates only
    /// the Report. Counting inside <c>BuildReport</c> conflated them, so a sender who cleared one bit was
    /// refused <em>and</em> left no trace in <c>usmStats</c> — the place an operator looks to see a v3 scan
    /// in progress (A14).
    /// </remarks>
    /// <param name="request">The message being refused.</param>
    /// <param name="stat">The usmStats counter this refusal increments.</param>
    /// <param name="signer">The credential to sign the Report with, when there is one.</param>
    private UsmOutcome Refuse(V3Message request, Oid stat, UsmCredentials? signer)
    {
        SnmpValue counted = Count(stat);
        return new(Reportable(request) ? BuildReport(request, stat, counted, signer) : null, UsmStats.NameOf(stat));
    }

    // RFC 3414 §3.2 (7): timely iff the request's boots equal ours and its time is within ±150s of ours
    // (and our boots haven't hit the 2^31-1 ceiling). Our boots/time are the authoritative clock.
    private bool IsTimely(UsmSecurityParameters security)
    {
        var clock = _identity.ReadClock();
        return clock.Boots != int.MaxValue && security.EngineBoots == clock.Boots
            && Math.Abs(clock.Time - security.EngineTime) <= TimeWindowSeconds;
    }

    // Increment one usmStats counter and return its new value — the Counter32 the Report carries.
    private SnmpValue Count(Oid stat)
        => SnmpValue.Counter32(unchecked((uint)_stats.AddOrUpdate(stat, 1, static (_, n) => n + 1)));

    // A Report PDU (RFC 3414 §3.2 / RFC 3412 §7.1) naming one usmStats counter, with our authoritative
    // boots/time so the manager can resynchronize. Signed with `signer` (authNoPriv — never encrypted, so
    // the manager can read the clock) or, with no signer, unauthenticated: the engine-ID and user-name
    // discovery Reports have no shared key yet, and unsupportedSecLevels / decryptionErrors follow
    // net-snmp in going out noAuthNoPriv. Only notInTimeWindows is authenticated, as §3.2 step 7 requires:
    // the manager must not adopt a clock from a Report it cannot verify.
    private byte[] BuildReport(V3Message request, Oid statsOid, SnmpValue counted, UsmCredentials? signer)
    {
        var reportPdu = new Pdu
        {
            Type = PduType.Report,
            // RFC 3412 §7.1: a Report answering a message whose scoped PDU could not be recovered has no
            // request-id to echo and carries 0 — msgID is what correlates it (§6.1), and it does.
            RequestId = request.ScopedPdu?.Pdu.RequestId ?? 0,
            Varbinds = new[] { new Varbind(statsOid, counted) },
        };
        var clock = _identity.ReadClock();
        var report = new V3Message
        {
            MessageId = request.MessageId,
            Reportable = false,
            Security = new UsmSecurityParameters
            {
                EngineId = _engineId,
                EngineBoots = clock.Boots,
                EngineTime = clock.Time,
                UserName = request.Security.UserName,
            },
            ScopedPdu = new ScopedPdu { ContextEngineId = _engineId, Pdu = reportPdu },
        };
        // (Encoding the signed Report with full authPriv credentials once crashed here: the priv branch
        // requires a salt this path never supplied, silently stranding every authPriv manager after a reboot.)
        UsmCredentials credentials = signer is { } s
            ? s with { Priv = PrivProtocol.None, PrivKey = Array.Empty<byte>() }
            : new UsmCredentials { UserName = request.Security.UserName };
        return V3Codec.Encode(report, credentials, default);
    }

    // Identical derivation to the client (V3SnmpChannel): auth key from the auth password, priv key from the
    // priv password using the AUTH protocol's hash — both localized to this engine ID.
    // Through the sealed-secret overloads: the passphrase is revealed as octets and zeroed once the key
    // exists, never as an immortal string (see UsmCrypto's "from a sealed secret" note).
    // Validated first: a store is a deployment's own code and need not have, and a user with nothing to derive
    // from -- or on a protocol this host's cryptography withholds -- would otherwise surface from inside the
    // derivation, as the hash's or the provider's exception, naming no user. The user's own rule names both.
    private static UsmCredentials Localize(UsmUser user, byte[] engineId)
    {
        user.Validate();
        byte[] authKey = user.Auth != AuthProtocol.None
            ? user.LocalizedAuthKey(engineId)
            : Array.Empty<byte>();
        byte[] privKey = user.Priv != PrivProtocol.None
            ? user.LocalizedPrivKey(engineId)
            : Array.Empty<byte>();
        return new UsmCredentials
        {
            UserName = user.UserName,
            Auth = user.Auth,
            AuthKey = authKey,
            Priv = user.Priv,
            PrivKey = privKey,
        };
    }
}
