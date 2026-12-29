// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Buffers.Binary;
using System.Collections.Frozen;
using System.Net;
using Fathom.Asn;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

using Fathom.Snmp;

namespace Fathom;

/// <summary>Thrown when a v3 reply fails USM authentication (a forged or corrupted message).</summary>
public sealed class SnmpAuthenticationException : SnmpException
{
    /// <summary>Initializes the exception.</summary>
    public SnmpAuthenticationException()
    {
    }

    /// <summary>Create an authentication failure.</summary>
    public SnmpAuthenticationException(string? message) : base(message)
    {
    }

    /// <summary>Initializes the exception with a message and an inner exception.</summary>
    public SnmpAuthenticationException(string? message, Exception? innerException) : base(message, innerException)
    {
    }

    /// <summary>Create an authentication failure that says which one it is.</summary>
    /// <param name="reason">Which failure.</param>
    /// <param name="message">What happened, for a person.</param>
    /// <param name="counter">The counter the engine's Report named, when a Report said so.</param>
    public SnmpAuthenticationException(SnmpAuthenticationFailure reason, string? message, Oid? counter = null) : base(message)
    {
        Reason = reason;
        Counter = counter;
    }

    /// <summary>Which failure this is, so a caller branches on it and not on the message.</summary>
    public SnmpAuthenticationFailure Reason { get; }

    /// <summary>The counter the engine's Report named (a usmStats object, RFC 3414 §5), when the failure came as a Report.</summary>
    public Oid? Counter { get; }

    // The failure a Report's counter means.
    internal static SnmpAuthenticationFailure Of(Oid? counter) => counter switch
    {
        null => SnmpAuthenticationFailure.Unspecified,
        _ when counter == UsmStats.UnknownUserNames => SnmpAuthenticationFailure.UnknownUserName,
        _ when counter == UsmStats.WrongDigests => SnmpAuthenticationFailure.WrongDigest,
        _ when counter == UsmStats.DecryptionErrors => SnmpAuthenticationFailure.DecryptionError,
        _ when counter == UsmStats.UnsupportedSecLevels => SnmpAuthenticationFailure.UnsupportedSecurityLevel,
        _ when counter == UsmStats.NotInTimeWindows => SnmpAuthenticationFailure.NotInTimeWindow,
        _ when counter == UsmStats.UnknownEngineIds => SnmpAuthenticationFailure.UnknownEngineId,
        _ => SnmpAuthenticationFailure.Unspecified,
    };
}

/// <summary>Which v3 security failure an <see cref="SnmpAuthenticationException"/> is: the outcomes of RFC 3414 §3.2, and what this side finds wrong with a reply.</summary>
public enum SnmpAuthenticationFailure
{
    /// <summary>The engine refused the request and named no cause this type knows.</summary>
    Unspecified,

    /// <summary>The agent has no such user (usmStatsUnknownUserNames).</summary>
    UnknownUserName,

    /// <summary>The authentication passphrase or protocol is not the agent's, or a reply's digest did not verify (usmStatsWrongDigests).</summary>
    WrongDigest,

    /// <summary>The privacy passphrase or protocol is not the agent's, or a reply did not decrypt (usmStatsDecryptionErrors).</summary>
    DecryptionError,

    /// <summary>The agent does not take the user at the level asked, or answered below it (usmStatsUnsupportedSecLevels).</summary>
    UnsupportedSecurityLevel,

    /// <summary>A message outside the time window, after the clocks were synchronised: a possible replay (usmStatsNotInTimeWindows).</summary>
    NotInTimeWindow,

    /// <summary>The engine does not answer to the engine ID it was addressed by (usmStatsUnknownEngineIDs).</summary>
    UnknownEngineId,
}

/// <summary>Supplies unique privacy salts (RFC 3826 §3.1 requires uniqueness per key).</summary>
public interface ISaltSource
{
    /// <summary>Fill an 8-byte salt (the <see cref="Random.NextBytes(Span{byte})"/> shape).</summary>
    void NextBytes(Span<byte> salt);
}

/// <summary>A monotonic 64-bit counter salt with a random start — unique for the process lifetime.</summary>
public sealed class CounterSaltSource : ISaltSource
{
    // Crypto-seeded (CA5394): RFC 3826 needs uniqueness, not secrecy — but a weak seed narrows the IV
    // space two processes could collide in, and the strong seed costs one call at construction.
    private long _counter = BitConverter.ToInt64(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8));

    /// <inheritdoc/>
    public void NextBytes(Span<byte> salt) => BinaryPrimitives.WriteInt64BigEndian(salt, Interlocked.Increment(ref _counter));
}

/// <summary>
/// <b>The engine cache, bounded by time.</b> USM engine state — engine id, boots, time, the user's keys
/// localized to it — is per (endpoint, user), costs a round trip to discover, and outlives the channels
/// that use it. It is held in the framework's <see cref="MemoryCache"/> with a sliding expiry, so a target
/// that has not been spoken to for a while (a discovered target that left, a decommissioned device) falls
/// out on its own, and the cache is bounded by what is in use rather than by everything ever seen.
/// </summary>
public sealed class UsmEngineCache : IDisposable
{
    /// <summary>How long an engine's state is kept after it was last used.</summary>
    public static TimeSpan DefaultRetention { get; } = TimeSpan.FromHours(1);

    // Keyed by (endpoint, user) — an EngineEntry carries USER-localized keys, so keying by endpoint alone
    // let a channel with different credentials silently reuse another user's localized keys (found by the
    // net-snmp integration rig: a wrong-password channel authenticated with the cached right-password keys).
    // UsmUser is a record: its value equality covers name, protocols, and passphrases.
    private readonly MemoryCache _entries;
    private readonly TimeSpan _retention;
    private readonly System.Threading.Lock _gate = new();

    /// <summary>A cache on the given clock, keeping an engine for <paramref name="retention"/> after its last use.</summary>
    /// <param name="clock">The clock expiry is measured on; the system clock by default.</param>
    /// <param name="retention">How long to keep an unused engine; <see cref="DefaultRetention"/> by default.</param>
    public UsmEngineCache(TimeProvider? clock = null, TimeSpan? retention = null)
    {
        _entries = new MemoryCache(new MemoryCacheOptions { Clock = new Clock(clock ?? TimeProvider.System) });
        _retention = retention ?? DefaultRetention;
    }

    /// <summary>The engine state for this endpoint and user, discovering it once if it is not known.</summary>
    /// <param name="endpoint">Which agent.</param>
    /// <param name="user">Whose localized keys — part of the key, since keys are per user.</param>
    /// <param name="discover">How to probe, when there is nothing cached.</param>
    /// <param name="cancellationToken">Stops THIS caller's wait; the shared probe runs on for whoever else is waiting.</param>
    public Task<EngineEntry> GetOrDiscoverAsync(IPEndPoint endpoint, UsmUser? user, Func<Task<EngineEntry>> discover, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(discover);
        (IPEndPoint, UsmUser?) key = (endpoint, user);
        Lazy<Task<EngineEntry>> lazy;
        // The gate makes the lookup-or-insert atomic, which the cache alone does not promise; the probe itself
        // runs outside it, once, inside the Lazy.
        lock (_gate)
            lazy = _entries.GetOrCreate(key, entry =>
            {
                entry.SlidingExpiration = _retention;
                Lazy<Task<EngineEntry>>? probe = null;
                return probe = new Lazy<Task<EngineEntry>>(() => ProbeAsync(key, discover, () => probe!));
            })!;
        return lazy.Value.WaitAsync(cancellationToken);
    }

    // The probe every caller waiting on this engine shares. One that fails takes its own entry out as it ends --
    // the single-flight rule CachingUsmUserStore keeps: clear the slot even when the read threw -- so its
    // failure is the answer of those who were waiting on it and of nobody who asks afterwards. Left in place
    // until the next lookup noticed, a failed probe was handed to that next caller before it was removed.
    private async Task<EngineEntry> ProbeAsync((IPEndPoint, UsmUser?) key, Func<Task<EngineEntry>> discover, Func<Lazy<Task<EngineEntry>>> self)
    {
        bool discovered = false;
        try
        {
            EngineEntry entry = await discover().ConfigureAwait(false);
            discovered = true;
            return entry;
        }
        finally
        {
            if (!discovered)
            {
                lock (_gate)
                    if (_entries.TryGetValue(key, out Lazy<Task<EngineEntry>>? current) && ReferenceEquals(current, self())) _entries.Remove(key);
            }
        }
    }

    /// <summary>
    /// What is known of an engine right now, without asking it: <see langword="false"/> when it was never discovered, is
    /// being discovered, or was last used longer ago than the retention. After a read that timed out, it says whether the
    /// device is alive (it answered discovery, unless the user names its engine ID), and <see cref="EngineEntry.IsAuthenticated"/> whether it took the user's key.
    /// </summary>
    /// <param name="endpoint">Which agent.</param>
    /// <param name="user">Whose localized keys.</param>
    /// <param name="engine">What is known.</param>
    public bool TryGetValue(IPEndPoint endpoint, UsmUser? user, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out EngineEntry? engine)
    {
        engine = _entries.TryGetValue((endpoint, user), out Lazy<Task<EngineEntry>>? held) && held is { IsValueCreated: true, Value: { IsCompletedSuccessfully: true } known }
            ? known.Result
            : null;
        return engine is not null;
    }

    /// <summary>Record engine state learned outside a discovery probe.</summary>
    /// <param name="endpoint">Which agent.</param>
    /// <param name="user">Whose localized keys.</param>
    /// <param name="entry">What was learned.</param>
    public void Set(IPEndPoint endpoint, UsmUser? user, EngineEntry entry)
        => _entries.Set((endpoint, user), new Lazy<Task<EngineEntry>>(Task.FromResult(entry)), new MemoryCacheEntryOptions { SlidingExpiration = _retention });

    /// <summary>Forget an engine (it answered usmStatsUnknownEngineIDs for the ID we hold: re-provisioned), so the next call rediscovers.</summary>
    /// <param name="endpoint">Which agent.</param>
    /// <param name="user">Whose localized keys.</param>
    public void Evict(IPEndPoint endpoint, UsmUser? user) => _entries.Remove((endpoint, user));

    /// <summary>How many engines are held right now.</summary>
    public int Count => _entries.Count;

    /// <inheritdoc/>
    public void Dispose() => _entries.Dispose();

    // The cache reads its clock through the framework's older seam; this is the one adapter, over the one clock.
    private sealed class Clock(TimeProvider clock) : Microsoft.Extensions.Internal.ISystemClock
    {
        public DateTimeOffset UtcNow => clock.GetUtcNow();
    }
}

/// <summary>What a v3 exchange says that the events every channel shares do not.</summary>
internal static partial class V3Log
{
    [LoggerMessage(EventId = 1051, Level = LogLevel.Warning, Message = "A reply from {EndPoint} (message-id {MessageId}) failed USM authentication and was discarded; still waiting for one that authenticates")]
    public static partial void V3ReplyDiscarded(this ILogger logger, IPEndPoint endPoint, int messageId);
}

/// <summary>Cached authoritative-engine state and localized keys.</summary>
public sealed record EngineEntry(ReadOnlyMemory<byte> EngineId, int Boots, int Time, long DiscoveredTimestamp, ReadOnlyMemory<byte> AuthKey, ReadOnlyMemory<byte> PrivKey)
{
    /// <summary>
    /// The largest message the engine said it accepts (its <c>msgMaxSize</c>, RFC 3412 §6.2), so a GET is
    /// packed into requests it will take. Learned from the discovery Report: a size, not a security value — a
    /// forged one can only make the manager ask in smaller parts, never accept anything it would not.
    /// </summary>
    public int MaxMessageSize { get; init; } = SnmpRequestBudget.Datagram;

    /// <summary>
    /// Whether a message the engine signed with this user's key has been accepted (RFC 3414 §3.2). An engine that answered
    /// discovery and is not this did not accept the user, or has not been asked; for a user without authentication it never is.
    /// </summary>
    public bool IsAuthenticated { get; init; }

    // RFC 3412 §6.2's floor: 484, the RFC 3417 §3.1 size every SNMP entity must accept.
    internal const int MinMessageSize = 484;

    /// <summary>Estimated current engineTime = discovered time + elapsed seconds since discovery.</summary>
    /// <param name="time">The clock the elapsed span is measured on.</param>
    public int CurrentTime(TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(time);
        return Time + (int)time.GetElapsedTime(DiscoveredTimestamp).TotalSeconds;
    }
}

/// <summary>
/// The SNMPv3/USM request/reply channel. On first use it discovers the authoritative engine (an
/// empty-engineID probe that draws a Report), localizes the user's keys to that engine, and caches
/// both. Requests are then encoded with <see cref="V3Codec"/>, correlated by msgID over the shared
/// transport (direct await), and verified/decrypted on return — a reply that fails authentication is discarded
/// and the request stays outstanding (RFC 3414 §3.2 step 6), wherever the exchange beneath can go on waiting.
/// An auth user's clock starts at zero and is
/// learned from AUTHENTICATED messages only (RFC 3414 §4, §3.2 7b): a time-window Report triggers one
/// resync-and-retry — or, when its clock is behind what was already seen (an engine restarted without keeping
/// snmpEngineBoots), one discovery from nothing — an unknownEngineIDs Report one rediscovery, and a Report naming a credential failure
/// surfaces as <see cref="SnmpAuthenticationException"/> naming the counter. Like <see cref="SnmpChannel"/>,
/// cheap to construct — engine state lives in the shared cache.
/// </summary>
public sealed class V3SnmpChannel : ISnmpChannel, IFathomCircuit
{
    private readonly ISnmpExchange _exchange;

    /// <inheritdoc/>
    public FathomCircuit Circuit => (_exchange as IFathomCircuit)?.Circuit ?? FathomCircuit.None;
    private readonly IRequestIdSource _ids;
    private readonly ISaltSource _salt;
    private readonly UsmEngineCache _engines;
    private readonly UsmUser _user;
    private readonly ILogger _logger;
    // §3: TimeProvider, not Stopwatch inline — this clock estimates the authoritative engineTime between
    // discoveries, so RFC 3414 §3.2(7b) timeliness is decided on it and must be movable under test.
    private readonly TimeProvider _time;
    private readonly SnmpClientTelemetry _telemetry;

    /// <summary>Open a v3 channel to <paramref name="target"/>.</summary>
    /// <param name="exchange">The request/reply substrate beneath it.</param>
    /// <param name="ids">Where request and message ids come from.</param>
    /// <param name="salt">Where privacy salts come from.</param>
    /// <param name="engines">The shared engine cache — discovery is a round trip, so it outlives channels.</param>
    /// <param name="target">Which device, and as which USM user.</param>
    /// <param name="logger">Where the exchange reports itself.</param>
    /// <param name="timeProvider">
    /// The clock that estimates the authoritative engine's time between discoveries, so RFC 3414 §3.2(7b)
    /// timeliness is decided on something a test can move.
    /// </param>
    /// <param name="metrics">Where each operation is measured; the package's own meter when <see langword="null"/>.</param>
    public V3SnmpChannel(ISnmpExchange exchange, IRequestIdSource ids, ISaltSource salt, UsmEngineCache engines, SnmpTarget target, ILogger? logger = null, TimeProvider? timeProvider = null, FathomMetrics? metrics = null)
    {
        ArgumentNullException.ThrowIfNull(exchange);
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentNullException.ThrowIfNull(salt);
        ArgumentNullException.ThrowIfNull(engines);
        ArgumentNullException.ThrowIfNull(target);
        _exchange = exchange;
        _ids = ids;
        _salt = salt;
        _engines = engines;
        Target = target;
        _user = target.User ?? throw new ArgumentException("a v3 target requires a UsmUser", nameof(target));
        // At composition, never per operation: a credential that cannot work should fail where the target
        // was written, not as a timeout at the first read.
        _user.Validate(nameof(target));
        _logger = logger ?? NullLogger.Instance;
        _time = timeProvider ?? TimeProvider.System;
        _telemetry = new SnmpClientTelemetry(target, exchange, metrics, _time);
    }

    /// <inheritdoc/>
    public SnmpTarget Target { get; }

    /// <inheritdoc/>
    public IAsyncEnumerable<SnmpVariableSample> GetAsync(
        IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(objects);
        return _telemetry.Operation(FathomTelemetryNames.SpanGet, FittedAsync(objects, cancellationToken));
    }

    // As many PDUs as it takes to fit the smaller of RFC 3417's unfragmented size and the engine's own
    // msgMaxSize, read as one GET; a tooBig is asked again for less, and remembered.
    private IAsyncEnumerable<SnmpVariableSample> FittedAsync(IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken)
        => SnmpRequestBudget.GetAsync(
            SnmpChannel.Asking(objects),
            BudgetAsync,
            (part, ct) => StreamAsync(PduType.GetRequest, part, ct),
            refused => _logger.OperationSplit(PduType.GetRequest, Target.ResolvedEndPoint, refused, 0),
            cancellationToken);

    /// <inheritdoc/>
    public IAsyncEnumerable<SnmpVariableSample> SetAsync(
        IReadOnlyList<Varbind> values, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(values);
        // One PDU, always: RFC 3416 §4.2.5 makes a SET one transaction, and two PDUs would be two.
        return _telemetry.Operation(FathomTelemetryNames.SpanSet, StreamAsync(PduType.SetRequest, SnmpChannel.Writing(values), cancellationToken));
    }

    /// <summary>
    /// What the bindings of one v3 GET may spend: the smaller of RFC 3417's unfragmented size and the engine's
    /// <c>msgMaxSize</c>, less the envelope — the header, the USM parameters and the scoped PDU, encoded with
    /// this user's real credentials rather than estimated — and less what encryption and growing lengths can
    /// add once bindings are in it: a DES block of padding, two bytes for each of the five enclosing lengths
    /// (binding list, PDU, scoped PDU, its encryption wrapper, message), and the engine clock's widest integers.
    /// </summary>
    private async ValueTask<int> BudgetAsync(CancellationToken cancellationToken)
    {
        EngineEntry engine = await GetEngineAsync(cancellationToken).ConfigureAwait(false);
        var empty = new V3Message
        {
            MessageId = int.MaxValue,
            Reportable = true,
            Security = new UsmSecurityParameters { EngineId = engine.EngineId, EngineBoots = engine.Boots, EngineTime = engine.CurrentTime(_time), UserName = _user.UserName },
            ScopedPdu = new ScopedPdu { ContextEngineId = engine.EngineId, ContextName = _user.ContextName, Pdu = new Pdu { Type = PduType.GetRequest, RequestId = int.MaxValue, Varbinds = [] } },
        };
        byte[] envelope = V3Codec.Encode(empty, Credentials(engine), stackalloc byte[8]);
        const int Growth = 8 + 5 * 2 + 2 * 4;
        return Math.Min(SnmpRequestBudget.Unfragmented, engine.MaxMessageSize) - envelope.Length - Growth;
    }

    private UsmCredentials Credentials(EngineEntry engine) => new()
    {
        UserName = _user.UserName,
        Auth = _user.Auth,
        AuthKey = engine.AuthKey,
        Priv = _user.Priv,
        PrivKey = engine.PrivKey,
    };

    /// <inheritdoc/>
    /// <remarks>
    /// GETNEXT in a loop, and it cannot be otherwise: each request depends on the last reply, so the round
    /// trips are inherently serial. That is the protocol rather than a limitation of the shape — and it is
    /// exactly why yielding matters, since a caller acts on row one while row two is still in flight.
    /// <para>A walk rooted at an instance answers the instance, as on v1/v2c (<c>snmpwalk sysName.0</c>).</para>
    /// </remarks>
    public IAsyncEnumerable<SnmpVariableSample> WalkAsync(
        SnmpObjectReference root, CancellationToken cancellationToken = default)
    {
        SnmpChannel.Named(root);
        var beyond = new System.Runtime.CompilerServices.StrongBox<bool>();
        return _telemetry.Operation(FathomTelemetryNames.SpanWalk, SnmpChannel.OrInstanceAsync(SubtreeAsync(root, beyond, cancellationToken), root, beyond, FittedAsync, Target, cancellationToken));
    }

    /// <inheritdoc/>
    public IAsyncEnumerable<SnmpVariableSample> GetNextAsync(
        IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(objects);
        return _telemetry.Operation(FathomTelemetryNames.SpanGetNext, StreamAsync(PduType.GetNextRequest, SnmpChannel.Asking(objects), cancellationToken));
    }

    /// <inheritdoc/>
    public IAsyncEnumerable<SnmpVariableSample> GetBulkAsync(
        IReadOnlyList<SnmpObjectReference> objects, int nonRepeaters, int maxRepetitions, CancellationToken cancellationToken = default)
    {
        SnmpChannel.RequireBulk(objects, nonRepeaters, maxRepetitions);
        // A GETBULK carries non-repeaters and max-repetitions where a response carries error-status and index.
        return _telemetry.Operation(FathomTelemetryNames.SpanGetBulk, StreamAsync(PduType.GetBulkRequest, SnmpChannel.Asking(objects), cancellationToken, nonRepeaters, maxRepetitions));
    }

    private async IAsyncEnumerable<SnmpVariableSample> SubtreeAsync(
        SnmpObjectReference root,
        System.Runtime.CompilerServices.StrongBox<bool> beyond,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        Oid subtree = root.Oid;
        Oid cursor = subtree;
        int read = 0;
        int repetitions = Target.MaxRepetitions;

        while (true)
        {
            IReadOnlyList<Varbind> reply;
            try
            {
                reply = await ExecuteAsync(PduType.GetBulkRequest, [new Varbind(cursor, SnmpValue.Null)], 0, repetitions, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (SnmpErrorException refused) when (refused.ErrorStatus == SnmpErrorStatus.TooBig && repetitions > 1)
            {
                repetitions /= 2;
                continue;
            }

            if (reply.Count == 0) throw SnmpChannel.NoBindings(Target.ResolvedEndPoint, cursor);

            DateTimeOffset at = _time.GetUtcNow();
            foreach (Varbind varbind in reply)
            {
                // The same ends as the v1/v2c walk: the agent ran out of tree, or left the subtree we asked
                // about. And the same failure: an OID that did not increase (RFC 3416 §4.2.2) is an agent
                // that loops for ever, so the walk stops there -- as a protocol failure after the rows already
                // yielded, never as an end the caller cannot tell from a complete walk.
                if (varbind.Value.IsException || !varbind.Oid.StartsWith(subtree))
                {
                    beyond.Value = true;                        // the agent pointed past the subtree: it has an end
                    yield break;
                }

                if (varbind.Oid.CompareTo(cursor) <= 0) throw SnmpChannel.NotIncreasing(Target.ResolvedEndPoint, cursor, varbind.Oid);
                if (++read > Target.MaxWalkRows) throw SnmpChannel.OverBudget(Target.ResolvedEndPoint, subtree, Target.MaxWalkRows);

                cursor = varbind.Oid;
                yield return new SnmpVariableSample(varbind.Oid, varbind.Value, at) { Target = Target.Name };
            }
        }
    }

    /// <summary>
    /// <b>Change a user's keys on the agent</b> (RFC 3414 §5): one SET of the <c>KeyChange</c> columns of
    /// <c>usmUserTable</c>, so neither new key crosses the wire. The keys are localized to the agent's engine, which
    /// is discovered first if it is not known.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The user this channel speaks as changes its own keys through <c>usmUserOwnAuthKeyChange</c> and
    /// <c>usmUserOwnPrivKeyChange</c>, which an agent lets only that user write. Another user's keys
    /// (<paramref name="current"/> naming someone else) go through <c>usmUserAuthKeyChange</c> and
    /// <c>usmUserPrivKeyChange</c>, which the agent's access control decides.
    /// </para>
    /// <para>
    /// A <c>KeyChange</c> changes a key, never a protocol: <paramref name="replacement"/> keeps the user's name and its
    /// authentication and privacy protocols. Once this channel's own keys have changed it can no longer speak as the
    /// old user, and its engine entry is dropped: open a channel with <paramref name="replacement"/> to go on.
    /// </para>
    /// </remarks>
    /// <param name="replacement">The user with its new passphrases or keys.</param>
    /// <param name="current">The user whose keys change, with the keys in force; this channel's own user when null.</param>
    /// <param name="cancellationToken">Stops the exchange.</param>
    /// <exception cref="ArgumentException"><paramref name="replacement"/> renames the user or changes a protocol, or there is no key to change.</exception>
    /// <exception cref="SnmpErrorException">The agent refused the SET.</exception>
    public async Task ChangeKeysAsync(UsmUser replacement, UsmUser? current = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(replacement);
        current ??= _user;
        if (!string.Equals(replacement.UserName, current.UserName, StringComparison.Ordinal) || replacement.Auth != current.Auth || replacement.Priv != current.Priv)
            throw new ArgumentException($"a KeyChange keeps the user and its protocols: '{current.UserName}' {current.Auth}/{current.Priv}", nameof(replacement));
        if (current.Auth is AuthProtocol.None)
            throw new ArgumentException($"'{current.UserName}' has no keys to change", nameof(current));
        replacement.Validate(nameof(replacement));

        EngineEntry engine = await GetEngineAsync(cancellationToken).ConfigureAwait(false);
        ReadOnlySpan<byte> engineId = engine.EngineId.Span;
        bool own = string.Equals(current.UserName, _user.UserName, StringComparison.Ordinal);
        var bindings = new List<Varbind>(2);
        byte[] oldAuth = current.LocalizedAuthKey(engineId), newAuth = replacement.LocalizedAuthKey(engineId);
        byte[] oldPriv = current.LocalizedPrivKey(engineId), newPriv = replacement.LocalizedPrivKey(engineId);
        try
        {
            bindings.Add(new Varbind(
                UsmKeyChange.Instance(UsmKeyChange.Column(privacy: false, own), engineId, current.UserName),
                SnmpValue.OctetString(UsmKeyChange.Encode(current.Auth, oldAuth, newAuth))));
            if (current.Priv is not PrivProtocol.None)
                bindings.Add(new Varbind(
                    UsmKeyChange.Instance(UsmKeyChange.Column(privacy: true, own), engineId, current.UserName),
                    SnmpValue.OctetString(UsmKeyChange.Encode(current.Auth, oldPriv, newPriv))));
        }
        finally
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(oldAuth);
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(newAuth);
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(oldPriv);
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(newPriv);
        }

        await _telemetry.OperationAsync(FathomTelemetryNames.SpanSet, () => ExecuteAsync(PduType.SetRequest, bindings, 0, 0, cancellationToken)).ConfigureAwait(false);
        if (own) _engines.Evict(Target.ResolvedEndPoint, _user);   // the keys it holds are the old ones now
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The exchange and the engine cache are shared across a target's channels, so a channel never closes
    /// either — the same rule the v1/v2c channel follows.
    /// </remarks>
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    /// <summary>One exchange, streamed — the same shape the v1/v2c channel has, over the v3 envelope.</summary>
    private async IAsyncEnumerable<SnmpVariableSample> StreamAsync(
        PduType type,
        IReadOnlyList<Varbind> bindings,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken,
        int nonRepeaters = 0,
        int maxRepetitions = 0)
    {
        IReadOnlyList<Varbind> reply = await ExecuteAsync(type, bindings, nonRepeaters, maxRepetitions, cancellationToken).ConfigureAwait(false);
        DateTimeOffset at = _time.GetUtcNow();
        foreach (Varbind varbind in reply)
            yield return new SnmpVariableSample(varbind.Oid, varbind.Value, at) { Target = Target.Name };
    }

    /// <summary>
    /// The one v3 exchange loop — discovery, resync Reports, replay defense, retransmission — shared by the
    /// read/write verbs above and by the v3 notification sender, when it is rebuilt's informs (an inform IS a confirmed-class
    /// exchange; RFC 3413 §3.3's retransmit is this same loop).
    /// </summary>
    /// <param name="type">The operation.</param>
    /// <param name="bindings">Its variable bindings.</param>
    /// <param name="errorStatus">The PDU's error-status slot: a GETBULK's non-repeaters.</param>
    /// <param name="errorIndex">The PDU's error-index slot: a GETBULK's max-repetitions.</param>
    /// <param name="cancellationToken">Stops this caller's exchange.</param>
    /// <param name="contextEngineId">
    /// The contextEngineID the request names, when it is not the authoritative engine's own. A read or a write
    /// asks about the engine it is sent to; an inform is about its <i>sender</i> (RFC 3413 §3.3: the context is
    /// where the management information exists), though its receiver is the authoritative engine.
    /// </param>
    internal async Task<IReadOnlyList<Varbind>> ExecuteAsync(PduType type, IReadOnlyList<Varbind> bindings, int errorStatus, int errorIndex, CancellationToken cancellationToken, ReadOnlyMemory<byte> contextEngineId = default)
    {
        // Where the channel meets the wire: whatever fails beneath leaves saying which device it was (the filter names it and never catches).
        try
        {
            return await ExecuteOnWireAsync(type, bindings, errorStatus, errorIndex, contextEngineId, cancellationToken).ConfigureAwait(false);
        }
        catch (SnmpException failed) when (failed.Named(Target))
        {
            throw;
        }
    }

    private async Task<IReadOnlyList<Varbind>> ExecuteOnWireAsync(PduType type, IReadOnlyList<Varbind> bindings, int errorStatus, int errorIndex, ReadOnlyMemory<byte> contextEngineId, CancellationToken cancellationToken)
    {
        EngineEntry engine = await GetEngineAsync(cancellationToken).ConfigureAwait(false);

        bool authRequired = _user.Auth != AuthProtocol.None;
        // Each of the two Reports that ask the manager to LEARN something is honored once per exchange: the
        // clock (notInTimeWindows) and the engine ID (unknownEngineIDs, after which the clock may need
        // learning again). A second of either is an agent that will never agree, and the loop gives up.
        bool resynced = false, rediscovered = false, restarted = false;
        while (true)
        {
            var pdu = new Pdu { Type = type, RequestId = _ids.NextId(), ErrorStatus = errorStatus, ErrorIndex = errorIndex, Varbinds = bindings };
            _logger.OperationStarted(type, Target.ResolvedEndPoint, bindings.Count, pdu.RequestId);
            ReadOnlyMemory<byte> context = contextEngineId.IsEmpty ? engine.EngineId : contextEngineId;
            (V3Message reply, bool authenticated, bool decrypted) = await SendAsync(engine, pdu, context, cancellationToken).ConfigureAwait(false);

            if (authRequired && !authenticated)
            {
                // Nothing an unauthenticated envelope says is believed — not a clock, not data. EXCEPT the
                // Reports an engine can only send unauthenticated, because they say why it holds no key it
                // could sign with: unknownEngineIDs (it no longer answers to the ID we cached — RFC 3414 §4
                // makes rediscovery unsigned by construction, so this is honored once, and a forged one
                // costs one probe), and the credential failures (unknownUserNames, unsupportedSecLevels,
                // decryptionErrors, wrongDigests from agents that report it), which are surfaced by NAME
                // rather than as the timeout the caller would otherwise get — and never acted on beyond
                // that, so a forger's Report costs exactly what dropping the reply does.
                Oid? unsigned = reply.ScopedPdu is { Pdu.Type: PduType.Report } report ? StatOf(report) : null;
                if (unsigned is { } refused && UsmStats.IsCredentialFailure(refused)) throw CredentialFailure(refused);
                if (unsigned == UsmStats.UnknownEngineIds && !rediscovered)
                {
                    rediscovered = true;
                    engine = await RediscoverAsync(cancellationToken).ConfigureAwait(false);
                    continue;
                }
                // A reply that does not authenticate is discarded where the exchange can go on waiting for the
                // real one (SendAsync judges each datagram); what reaches here is the first datagram of an
                // exchange that cannot, or a Report this loop has already honored once.
                _logger.V3AuthFailed(Target.ResolvedEndPoint);
                throw unsigned is { } counter
                    ? new SnmpAuthenticationException(SnmpAuthenticationException.Of(counter), $"unauthenticated {NameOf(counter)} Report from {Target.ResolvedEndPoint}: the engine refused the request, and nothing it says unsigned is acted on twice (RFC 3414 §3.2)", counter)
                    : new SnmpAuthenticationException(SnmpAuthenticationFailure.WrongDigest, $"reply from {Target.ResolvedEndPoint} failed USM authentication");
            }
            // Authenticated, encrypted, and still no payload: the privacy key does not match (RFC 3414 §3.2 step 8).
            if (reply.ScopedPdu is not { } payload)
                throw new SnmpAuthenticationException(SnmpAuthenticationFailure.DecryptionError, $"reply from {Target.ResolvedEndPoint} authenticated but did not decrypt — the privacy passphrase does not match the engine's");

            // RFC 3414 §3.2 (7b), non-authoritative side: an authenticated message — Report or reply — whose
            // engine clock is behind what we already know is a replayed capture; authentication alone does
            // not prove freshness. One ahead of it is the engine's newer notion (latestReceivedEngineTime),
            // adopted so the next request is stamped from it rather than from an aging estimate.
            if (authenticated && !IsTimelyFromAuthoritative(engine, reply.Security))
            {
                // ... EXCEPT the one message that exists to say the manager's clock is wrong. An engine that
                // restarted without persisting snmpEngineBoots (common: many devices keep no boots across a
                // power cycle) comes back with the same engine id, the same or lower boots and a clock at zero,
                // and refuses every request with an authenticated notInTimeWindows Report carrying that clock.
                // RFC 3414 §3.2(7b) will not move latestReceivedEngineTime backwards on it, and following the
                // rule alone leaves the manager locked out of that engine until the process restarts.
                //
                // So once per exchange, and only on that Report, the engine is forgotten and discovered again
                // from nothing — exactly the state a manager that had never seen it starts in — and the warning
                // says the clock went backwards. Replay protection keeps its meaning: nothing is adopted from
                // the backward Report itself; the clock is learned afresh from the AUTHENTICATED exchange that
                // follows (discovery yields only the engine id, as it always does); an authenticated ANSWER
                // behind the window is still refused as a replay below; and a replayed Report gains an attacker
                // nothing a fresh manager would not give — it is signed over a msgID chosen at random for the
                // request it answers, so a capture cannot pair with a new request, and the most a forger who
                // could pair one achieves is one extra discovery round trip.
                if (payload.Pdu.Type == PduType.Report && StatOf(payload) == UsmStats.NotInTimeWindows && !restarted)
                {
                    restarted = true;
                    _logger.V3ClockWentBackwards(Target.ResolvedEndPoint, reply.Security.EngineBoots, reply.Security.EngineTime, engine.Boots, engine.CurrentTime(_time));
                    engine = await RediscoverAsync(cancellationToken).ConfigureAwait(false);
                    continue;
                }

                _logger.V3AuthFailed(Target.ResolvedEndPoint);
                throw new SnmpAuthenticationException(SnmpAuthenticationFailure.NotInTimeWindow, $"{(payload.Pdu.Type == PduType.Report ? "time-sync Report" : "reply")} from {Target.ResolvedEndPoint} outside the RFC 3414 time window (possible replay)");
            }
            // A noAuth user has nothing to protect with the clock, so it may follow whatever the engine says --
            // the engine that was asked, and no other. RFC 3412 §7.2 step 12b discards a message naming another
            // authoritative engine, and the key proves only who signed: adopted first and checked after, a
            // stranger's boots and time became the cached clock of the real engine, and every genuine reply
            // after it read as a replay. A Report naming another engine is still read below; its clock is not.
            if ((authenticated || !authRequired) && reply.Security.EngineId.Span.SequenceEqual(engine.EngineId.Span))
                engine = AdoptClock(engine, reply.Security, signed: authenticated && authRequired);

            if (payload.Pdu.Type == PduType.Report)
            {
                Oid? counter = StatOf(payload);
                if (counter is { } refused && UsmStats.IsCredentialFailure(refused)) throw CredentialFailure(refused);
                // RFC 3414 §4: the engine no longer answers to the ID we cached — re-provisioned, or a
                // different agent on the same address. Forget it and discover once; the fresh entry starts
                // with an unsynchronized clock, so a time-sync Report may legitimately follow.
                if (counter == UsmStats.UnknownEngineIds && !rediscovered)
                {
                    rediscovered = true;
                    engine = await RediscoverAsync(cancellationToken).ConfigureAwait(false);
                    continue;
                }
                // The time-sync Report (§3.2 step 7): its authenticated clock was adopted above — retry once.
                if (counter == UsmStats.NotInTimeWindows && !resynced)
                {
                    resynced = true;
                    _logger.V3TimeResync(Target.ResolvedEndPoint);
                    continue;
                }
                // A Report this loop cannot act on: one of the two it learns from, a second time, or a counter
                // outside them -- an unknown context, no handler for the PDU. The engine's reason is the
                // failure, so it is raised by name, never as an error status no agent sent.
                throw Unrecoverable(counter);
            }

            // RFC 3416 §4.2.1: what answers a request is a Response. A request reflected back by something that
            // holds no key corresponds binding for binding under a noAuth user, and carries the NULLs it was sent with.
            SnmpChannel.RequireResponse(payload.Pdu, type, Target.ResolvedEndPoint);

            // RFC 3412 §7.2 step 12b: the manager caches what it sent — the authoritative engine, the
            // security level, the context — and "if the values extracted from the incoming message differ
            // from the cached data, then ... the incoming message is discarded". RFC 3413 §3.1 (2) adds the
            // request-id. Authentication proves WHO sent the answer and nothing about WHICH question it
            // answers, so every one of these is a fact the signature does not constrain (V3HostilePeerTests).
            //
            // Checked here, after the Report handling above, because a Report is allowed to differ: an
            // unknownEngineIDs Report necessarily names another engine, and a time-sync Report is authNoPriv
            // by design (RFC 3414 §3.2) even for a privacy user. And before the error status is read, because the
            // rule is about the message whatever its PDU reports: an authPriv SET refused in the clear is the
            // same downgrade as one answered in the clear.
            RequireMatches(engine, reply, payload, pdu, context, decrypted);

            if (payload.Pdu.ErrorStatus != 0)
            {
                _logger.OperationError(type, Target.ResolvedEndPoint, payload.Pdu.Status, payload.Pdu.ErrorIndex, pdu.RequestId);
                throw new SnmpErrorException(payload.Pdu.Status, payload.Pdu.ErrorIndex, bindings);
            }

            // Same rule as v1/v2c. Authentication proves who sent the answer, never that it answers the
            // question — a compromised or broken agent authenticates a non-corresponding reply perfectly well.
            payload.Pdu.RequireAnswers(type, bindings, Target.ResolvedEndPoint);
            _logger.OperationCompleted(type, Target.ResolvedEndPoint, payload.Pdu.Varbinds.Count, pdu.RequestId);
            return payload.Pdu.Varbinds;
        }
    }

    /// <summary>
    /// Everything about a reply that the signature does not cover, checked against what was sent
    /// (RFC 3412 §7.2 step 12b; RFC 3413 §3.1 (2)).
    /// </summary>
    /// <remarks>
    /// The privacy one is first because it is the one that fails silently and dangerously. A user carrying a
    /// privacy passphrase sends authPriv; a reply that came back in the clear was readable by anyone on the
    /// path, and an operator who configured AES has no other way to find that out. The codec has always
    /// answered the question — <c>V3Codec.Decode</c> reports <c>decrypted</c> beside <c>authenticated</c> —
    /// and this is the only place that can act on it.
    /// </remarks>
    private void RequireMatches(EngineEntry engine, V3Message reply, ScopedPdu payload, Pdu sent, ReadOnlyMemory<byte> context, bool decrypted)
    {
        if (_user.Priv != PrivProtocol.None && !decrypted)
        {
            _logger.V3AuthFailed(Target.ResolvedEndPoint);
            throw new SnmpAuthenticationException(SnmpAuthenticationFailure.UnsupportedSecurityLevel,
                $"{Target.ResolvedEndPoint} answered an authPriv request without privacy: the reply authenticated " +
                "but was not encrypted, so its contents travelled in the clear (RFC 3412 §7.2 step 12b)");
        }

        if (!reply.Security.EngineId.Span.SequenceEqual(engine.EngineId.Span))
            throw new SnmpProtocolException(
                $"{Target.ResolvedEndPoint} answered as authoritative engine {Hex(reply.Security.EngineId)} when the " +
                $"request was sent to {Hex(engine.EngineId)}; RFC 3412 §7.2 step 12b discards a reply that does not " +
                "match the cached engine, and believing it would adopt a stranger's clock for this one");

        if (!payload.ContextEngineId.Span.SequenceEqual(context.Span))
            throw new SnmpProtocolException(
                $"{Target.ResolvedEndPoint} answered from context engine {Hex(payload.ContextEngineId)} when the request " +
                $"named {Hex(context)}; those are different objects under the same OIDs (RFC 3412 §7.2 step 12b)");

        string asked = _user.ContextName ?? string.Empty;
        if (!string.Equals(payload.ContextName, asked, StringComparison.Ordinal))
            throw new SnmpProtocolException(
                $"{Target.ResolvedEndPoint} answered from context '{payload.ContextName}' when the request named " +
                $"'{asked}' (RFC 3412 §7.2 step 12b)");

        if (payload.Pdu.RequestId != sent.RequestId)
            throw new SnmpProtocolException(
                $"{Target.ResolvedEndPoint} answered request-id {payload.Pdu.RequestId} for request {sent.RequestId}; " +
                "RFC 3413 §3.1 (2) discards a response whose request-id is not the one that was sent. The msgID pairs " +
                "the datagrams, the request-id pairs the operations, and only the second says which answer this is");
    }

    private static string Hex(ReadOnlyMemory<byte> value) => Convert.ToHexString(value.Span);

    // The usmStats instance a Report names (RFC 3414 §3.2: one varbind, the counter), or null for a Report
    // carrying none.
    private static Oid? StatOf(ScopedPdu report) => report.Pdu.Varbinds.Count > 0 ? report.Pdu.Varbinds[0].Oid : null;

    private SnmpAuthenticationException CredentialFailure(Oid counter)
    {
        _logger.V3AuthFailed(Target.ResolvedEndPoint);
        // What each credential counter means for the one asking (RFC 3414 §3.2 steps 4, 5, 6 and 8), so the failure
        // says what to change rather than only which counter moved.
        string why = counter switch
        {
            _ when counter == UsmStats.UnknownUserNames => $"the agent has no user '{_user.UserName}'",
            _ when counter == UsmStats.WrongDigests => $"the authentication passphrase or protocol for '{_user.UserName}' is not the agent's",
            _ when counter == UsmStats.DecryptionErrors => $"the privacy passphrase or protocol for '{_user.UserName}' is not the agent's",
            _ when counter == UsmStats.UnsupportedSecLevels => $"the agent does not take '{_user.UserName}' at {Level(_user)}",
            _ => $"the engine refused user '{_user.UserName}'",
        };
        return new SnmpAuthenticationException(SnmpAuthenticationException.Of(counter), $"{UsmStats.NameOf(counter)} Report from {Target.ResolvedEndPoint}: {why} (RFC 3414 §3.2)", counter);

        static SnmpSecurityLevel Level(UsmUser user)
            => user.Auth == AuthProtocol.None ? SnmpSecurityLevel.NoAuthNoPriv : user.Priv == PrivProtocol.None ? SnmpSecurityLevel.AuthNoPriv : SnmpSecurityLevel.AuthPriv;
    }

    // The Report that ends an exchange without being a credential failure, in the family the credential
    // failures are raised in: an engine's refusal, said with the counter it named.
    private SnmpAuthenticationException Unrecoverable(Oid? counter)
    {
        _logger.V3AuthFailed(Target.ResolvedEndPoint);
        return new SnmpAuthenticationException(SnmpAuthenticationException.Of(counter), counter switch
        {
            null => $"a Report naming no counter from {Target.ResolvedEndPoint}: the engine refused the request and did not say why",
            { } again when again == UsmStats.NotInTimeWindows || again == UsmStats.UnknownEngineIds
                => $"{NameOf(again)} Report from {Target.ResolvedEndPoint} again, after this manager did what the first one asked: the engine and this manager will not agree (RFC 3414 §3.2)",
            { } other => $"{NameOf(other)} Report from {Target.ResolvedEndPoint}: the engine refused the request",
        }, counter);
    }

    // A counter by the name its RFC gives it, or by its OID when it has none here.
    private static string NameOf(Oid counter) => UsmStats.NameOf(counter) ?? ReportCounters.GetValueOrDefault(counter) ?? counter.ToString();

    // What a Report can name beyond usmStats: the message-processing counters of RFC 3412 §7.2 (snmpMPDStats) and
    // the context counters of RFC 3413 §3.2 (SNMP-TARGET-MIB). The table is the lookup, as UsmStats' is.
    private static readonly FrozenDictionary<Oid, string> ReportCounters = new Dictionary<Oid, string>
    {
        [Oid.Parse("1.3.6.1.6.3.11.2.1.1.0")] = "snmpUnknownSecurityModels",
        [Oid.Parse("1.3.6.1.6.3.11.2.1.2.0")] = "snmpInvalidMsgs",
        [Oid.Parse("1.3.6.1.6.3.11.2.1.3.0")] = "snmpUnknownPDUHandlers",
        [Oid.Parse("1.3.6.1.6.3.12.1.4.0")] = "snmpUnavailableContexts",
        [Oid.Parse("1.3.6.1.6.3.12.1.5.0")] = "snmpUnknownContexts",
    }.ToFrozenDictionary();

    // RFC 3414 §3.2 (7b): from the non-authoritative side, a message is timely iff the authoritative boots
    // moved FORWARD (reboot), or match with time no more than the 150 s window behind our tracked clock —
    // and never once the engine has latched at the boots ceiling.
    private bool IsTimelyFromAuthoritative(EngineEntry engine, UsmSecurityParameters security)
        => security.EngineBoots != int.MaxValue
           && (security.EngineBoots > engine.Boots
               || (security.EngineBoots == engine.Boots && security.EngineTime >= engine.CurrentTime(_time) - 150));

    private async Task<(V3Message Reply, bool Authenticated, bool Decrypted)> SendAsync(EngineEntry engine, Pdu pdu, ReadOnlyMemory<byte> contextEngineId, CancellationToken cancellationToken)
    {
        // The v3 envelope is bounded by the RFCs' own limits — engine ids, user and context names of at most
        // 32 octets (RFC 3411 §5, RFC 3414 §5), a 48-octet MAC, an 8-octet salt — so well under this.
        SnmpRequestBudget.RequireSendable(pdu.Varbinds, static () => V3EnvelopeCeiling, Target.ResolvedEndPoint);
        UsmCredentials credentials = Credentials(engine);
        bool authRequired = _user.Auth != AuthProtocol.None;

        // What the last datagram judged was: a message, or the reason it is not one.
        Read? read = null;

        // RFC 3414 §3.2 step 6 and RFC 3412 §7.2: a message that fails authentication is DISCARDED -- the
        // request stays outstanding. The msgID travels in the clear, so whoever can see a request can answer it
        // first; taken as the reply, one forged datagram failed the exchange and the genuine reply behind it
        // was dropped as unmatched. So each datagram is judged here, where the keys are, and the exchange goes
        // on waiting inside the same timeout when this refuses one. A Report is never refused: the ones an
        // engine can only send unsigned are how it says why it holds no key to sign with, and ExecuteAsync
        // decides what each is worth. Nor is a datagram that is not a message at all: that is the peer's
        // failure, raised below.
        bool Vet(ReadOnlyMemory<byte> datagram)
        {
            read = Decode(datagram, credentials);
            if (read.Failure is not null || !authRequired || read.Authenticated) return true;
            if (read.Message!.ScopedPdu is { Pdu.Type: PduType.Report }) return true;
            _logger.V3ReplyDiscarded(Target.ResolvedEndPoint, read.Message.MessageId);
            return false;
        }

        while (true)
        {
            int msgId = _ids.NextId();
            var message = new V3Message
            {
                MessageId = msgId,
                Reportable = true,
                Security = new UsmSecurityParameters
                {
                    EngineId = engine.EngineId,
                    EngineBoots = engine.Boots,
                    EngineTime = engine.CurrentTime(_time),
                    UserName = _user.UserName,
                },
                ScopedPdu = new ScopedPdu { ContextEngineId = contextEngineId, ContextName = _user.ContextName, Pdu = pdu },
            };
            byte[] request = Encode(message, credentials);

            ReadOnlyMemory<byte> replyBytes;
            try
            {
                using FathomMetrics.ActiveRequest _ = _telemetry.Request();
                replyBytes = _exchange is ResilientSnmpExchange resilient
                    ? await resilient.ExchangeAsync(request, msgId, Target.ResolvedEndPoint, Target.Timeout, Vet, Renew, cancellationToken).ConfigureAwait(false)
                    : await _exchange.ExchangeAsync(request, msgId, Target.ResolvedEndPoint, Target.Timeout, Vet, cancellationToken).ConfigureAwait(false);

                (ReadOnlyMemory<byte>, int) Renew()
                {
                    read = null;
                    int next = _ids.NextId();
                    return (Encode(message with { MessageId = next }, credentials), next);
                }
            }
            catch (SnmpRequestIdInUseException)
            {
                continue;                       // another request to this engine drew the same msgID: nothing was sent, draw again
            }

            // An exchange that cannot judge handed back its first datagram unjudged.
            read ??= Decode(replyBytes, credentials);
            if (read.Failure is { } malformed) throw SnmpChannel.Undecodable(Target.ResolvedEndPoint, malformed);
            return (read.Message!, read.Authenticated, read.Decrypted);
        }
    }

    private byte[] Encode(V3Message message, UsmCredentials credentials)
    {
        Span<byte> salt = stackalloc byte[8];
        _salt.NextBytes(salt);
        return V3Codec.Encode(message, credentials, salt);
    }

    /// <summary>A datagram as the v3 message it is, with what the codec says of it — or the decoder's refusal, kept for whoever raises it.</summary>
    private sealed record Read(V3Message? Message, bool Authenticated, bool Decrypted, Exception? Failure);

    private static Read Decode(ReadOnlyMemory<byte> datagram, UsmCredentials? credentials)
    {
        try
        {
            V3Message message = V3Codec.Decode(datagram, _ => credentials, out bool authenticated, out bool decrypted);
            return new Read(message, authenticated, decrypted, null);
        }
        catch (Exception malformed) when (malformed is BerException or FormatException)
        {
            return new Read(null, false, false, malformed);
        }
    }

    private const int V3EnvelopeCeiling = 512;

    // The probe is shared by every caller waiting on this engine, so it runs on no caller's token: one that
    // stops waiting takes only its own wait with it (the token below), and the exchange's timeout bounds the probe.
    private Task<EngineEntry> GetEngineAsync(CancellationToken cancellationToken)
        => _engines.GetOrDiscoverAsync(Target.ResolvedEndPoint, Target.User, () => DiscoverAsync(CancellationToken.None), cancellationToken);

    // The cached engine answered usmStatsUnknownEngineIDs for its own ID: forget it, discover afresh.
    private Task<EngineEntry> RediscoverAsync(CancellationToken cancellationToken)
    {
        _engines.Evict(Target.ResolvedEndPoint, Target.User);
        return GetEngineAsync(cancellationToken);
    }

    private async Task<EngineEntry> DiscoverAsync(CancellationToken cancellationToken)
    {
        // The engine named up front (usmUserEngineID, Net-SNMP's -e): nothing to discover. Its clock starts at
        // zero, RFC 3414's own opening move, and is learned from the authenticated Report the first request draws.
        if (_user.EngineIdOctets() is { Length: > 0 } known)
        {
            EngineEntry named = Localize(known, 0, 0);
            _engines.Set(Target.ResolvedEndPoint, Target.User, named);
            return named;
        }

        return await _telemetry.OperationAsync(FathomTelemetryNames.SpanDiscover, () => ProbeAsync(cancellationToken)).ConfigureAwait(false);
    }

    private async Task<EngineEntry> ProbeAsync(CancellationToken cancellationToken)
    {
        // Discovery: an empty-engineID, noAuthNoPriv, reportable probe draws a Report carrying the
        // authoritative engineID/boots/time (RFC 3414 §4). Single-flight via the engine cache — concurrent
        // first callers await this one probe, which is why it runs on none of their tokens.
        ReadOnlyMemory<byte> replyBytes;
        while (true)
        {
            int msgId = _ids.NextId();
            var probe = new V3Message
            {
                MessageId = msgId,
                Reportable = true,
                Security = new UsmSecurityParameters { EngineId = Array.Empty<byte>(), UserName = string.Empty },
                ScopedPdu = new ScopedPdu
                {
                    ContextEngineId = Array.Empty<byte>(),
                    Pdu = new Pdu { Type = PduType.GetRequest, RequestId = _ids.NextId(), Varbinds = Array.Empty<Varbind>() },
                },
            };
            byte[] request = V3Codec.Encode(probe, new UsmCredentials { UserName = string.Empty }, default);
            try
            {
                using FathomMetrics.ActiveRequest _ = _telemetry.Request();
                replyBytes = _exchange is ResilientSnmpExchange resilient
                    ? await resilient.ExchangeAsync(request, msgId, Target.ResolvedEndPoint, Target.Timeout, null, Renew, cancellationToken).ConfigureAwait(false)
                    : await _exchange.ExchangeAsync(request, msgId, Target.ResolvedEndPoint, Target.Timeout, cancellationToken).ConfigureAwait(false);
                break;

                (ReadOnlyMemory<byte>, int) Renew()
                {
                    int next = _ids.NextId();
                    return (V3Codec.Encode(probe with { MessageId = next }, new UsmCredentials { UserName = string.Empty }, default), next);
                }
            }
            catch (SnmpRequestIdInUseException)
            {
                // another request to this engine drew the same msgID: nothing was sent, draw again
            }
        }

        Read read = Decode(replyBytes, null);
        if (read.Failure is { } malformed) throw SnmpChannel.Undecodable(Target.ResolvedEndPoint, malformed);
        V3Message report = read.Message!;

        // RFC 3414 §4: what answers the probe is a Report carrying the engine's snmpEngineID, which RFC 3411 §5
        // makes 5 to 32 octets (the codec has already refused one of any other length that is not empty).
        // Anything else teaches nothing, and keys localized to no engine would be keys to nobody.
        if (report.ScopedPdu is not { Pdu.Type: PduType.Report } || report.Security.EngineId.IsEmpty)
            throw new SnmpProtocolException(
                $"{Target.ResolvedEndPoint} answered engine discovery with " +
                (report.ScopedPdu is { } answered ? $"a {answered.Pdu.Type} PDU" : "a message whose payload cannot be read") +
                $" naming {(report.Security.EngineId.IsEmpty ? "no engine" : "engine " + Hex(report.Security.EngineId))}; " +
                "RFC 3414 §4 has a Report carrying its snmpEngineID (5 to 32 octets, RFC 3411 §5)");

        // RFC 3414 §4 / §3.2 (7b): the discovery Report is unauthenticated, so the only thing learned from
        // it is the engine ID. An auth user's clock starts at boots = time = 0 — the RFC's own opening
        // move — and is adopted from the AUTHENTICATED usmStatsNotInTimeWindows Report the first request
        // draws (or from the reply itself, when the engine's clock is within the window of zero). Adopting
        // the unsigned Report's clock instead let anyone who could spoof one datagram plant a boots value
        // above the engine's real one, after which every genuine Report read as a replay: a lock-out.
        // A noAuth user has no timeliness to keep (§3.2 step 7 judges authenticated messages only), so
        // the Report's values are as good as any and cost nothing to carry.
        bool authRequired = _user.Auth != AuthProtocol.None;
        EngineEntry entry = Localize(report.Security.EngineId,
            authRequired ? 0 : report.Security.EngineBoots,
            authRequired ? 0 : report.Security.EngineTime) with
        {
            MaxMessageSize = Math.Clamp(report.MaxSize, EngineEntry.MinMessageSize, SnmpRequestBudget.Datagram),
        };
        _engines.Set(Target.ResolvedEndPoint, Target.User, entry);
        if (_logger.IsEnabled(LogLevel.Debug))
            _logger.V3Discovered(Target.ResolvedEndPoint, Convert.ToHexString(report.Security.EngineId.Span), report.Security.EngineBoots, report.Security.EngineTime);
        return entry;
    }

    // RFC 3414 §3.2 (7b): latestReceivedEngineBoots/Time. An authenticated message whose clock is AHEAD of
    // our estimate — a reboot, or simply the engine's own second count outrunning our elapsed-time guess —
    // updates it; one behind leaves it alone (it already passed the window). Keys are unchanged (same
    // engine ID), so this is the record's `with`, not a rediscovery.
    private EngineEntry AdoptClock(EngineEntry current, UsmSecurityParameters authoritative, bool signed)
    {
        bool ahead = authoritative.EngineBoots > current.Boots
                     || (authoritative.EngineBoots == current.Boots && authoritative.EngineTime > current.CurrentTime(_time));
        signed |= current.IsAuthenticated;
        if (!ahead && signed == current.IsAuthenticated) return current;
        EngineEntry updated = ahead
            ? current with { Boots = authoritative.EngineBoots, Time = authoritative.EngineTime, DiscoveredTimestamp = _time.GetTimestamp(), IsAuthenticated = signed }
            : current with { IsAuthenticated = signed };
        _engines.Set(Target.ResolvedEndPoint, Target.User, updated);
        return updated;
    }

    // Through the sealed-secret overloads: the passphrase is revealed as octets and zeroed once the key
    // exists, never as an immortal string (see UsmCrypto's "from a sealed secret" note).
    private EngineEntry Localize(ReadOnlyMemory<byte> engineId, int boots, int time)
    {
        byte[] authKey = _user.Auth != AuthProtocol.None
            ? _user.LocalizedAuthKey(engineId.Span)
            : Array.Empty<byte>();
        byte[] privKey = _user.Priv != PrivProtocol.None
            ? _user.LocalizedPrivKey(engineId.Span)
            : Array.Empty<byte>();
        return new EngineEntry(engineId, boots, time, _time.GetTimestamp(), authKey, privKey);
    }

}
