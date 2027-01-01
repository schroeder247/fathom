// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Immutable;
using System.Net;
using System.Threading.Channels;

namespace Fathom.Snmp;

/// <summary>
/// A target profile a channel speaks to — endpoint, version, credential, and the request/reply timing.
/// Immutable; a channel is a cheap façade carrying one of these (the IHttpClientFactory "named client"
/// analog).
/// </summary>
[System.Diagnostics.DebuggerDisplay("{Name,nq} ({Version})")]
public sealed record SnmpTarget
{
    private readonly string? _name;
    private readonly EndPoint _endPoint = null!;
    private readonly IPEndPoint? _resolved;
    private IPEndPoint? Destination => _resolved ?? _endPoint as IPEndPoint;

    // IPEndPoint and even IPAddress.ScopeId are mutable. Only the record and its copies share the
    // captured values. Never expose them to a caller or a pluggable exchange.
    private static IPEndPoint Snapshot(IPEndPoint source, int? port = null)
    {
        IPAddress address = source.Address;
        Span<byte> bytes = stackalloc byte[16];
        address.TryWriteBytes(bytes, out int length);
        IPAddress copy = length == 4 ? new IPAddress(bytes[..length]) : new IPAddress(bytes, address.ScopeId);
        return new IPEndPoint(copy, port ?? source.Port);
    }

    /// <summary>
    /// The agent endpoint <em>as configured</em> — a resolved <see cref="IPEndPoint"/> (a literal), or a
    /// <see cref="DnsEndPoint"/> naming a host still to resolve. Held unresolved so building a target does no
    /// I/O: a resolving policy turns a name into an address at ingestion (see <see cref="ResolvedEndPoint"/>),
    /// and this original is what export/display preserve, so a host name is never silently replaced by an IP.
    /// IP endpoints are copied on assignment and retrieval. Changing the configured endpoint in a record
    /// copy clears the previous resolution. Set a new resolution after setting the new endpoint.
    /// </summary>
    // Not a log tag: System.Net.EndPoint is abstract and overrides none of ToString/IConvertible/IFormattable,
    // so the logging generator refuses it (LOGGEN036). Nothing is lost -- Name renders exactly this, via
    // SnmpAddress.Describe(_endPoint), and Name is a tag.
    [Microsoft.Extensions.Logging.LogPropertyIgnore]
    // A port of 0 is no port: IPEndPoint.Parse("10.0.0.5") and a DnsEndPoint built without one both carry it, and a
    // datagram to port 0 goes nowhere. It is the SNMP port (RFC 3417 §3), as an address written without one is.
    public required EndPoint EndPoint
    {
        get => _endPoint is IPEndPoint ip ? Snapshot(ip) : _endPoint;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            EndPoint configured = value switch
            {
                IPEndPoint ip => Snapshot(ip, ip.Port == 0 ? SnmpPort : ip.Port),
                DnsEndPoint { Port: 0 } named => new DnsEndPoint(named.Host, SnmpPort, named.AddressFamily),
                _ => value,
            };
            if (_endPoint is not null && !_endPoint.Equals(configured)) _resolved = null;
            _endPoint = configured;
        }
    }

    private const int SnmpPort = SnmpAddress.DefaultPort;
    /// <summary>The resolved address, once a resolving policy has run — <c>null</c> for a named endpoint not yet
    /// resolved. A literal <see cref="EndPoint"/> needs no policy; <see cref="ResolvedEndPoint"/> reads it directly.</summary>
    // Not a log tag: EndPoint implements neither IFormattable nor IConvertible, so the logging generator
    // refuses it (LOGGEN036) -- and Address already carries what a reader wants anyway.
    [Microsoft.Extensions.Logging.LogPropertyIgnore]
    public IPEndPoint? Resolved
    {
        get => _resolved is null ? null : Snapshot(_resolved);
        init => _resolved = value is null ? null : Snapshot(value);
    }
    /// <summary>The address a channel actually sends to: the resolved value, or a literal endpoint directly.
    /// Throws when a named endpoint has not been resolved — a resolving policy must run before use.</summary>
    // Not a log tag either: a target logged by [LogProperties] before its name is resolved (identify's
    // Identified record, for one) would throw from inside the logger, turning a log line into a failed command.
    [Microsoft.Extensions.Logging.LogPropertyIgnore]
    public IPEndPoint ResolvedEndPoint => Destination is { } endpoint ? Snapshot(endpoint)
        : throw new InvalidOperationException(
            $"target '{Name}' endpoint '{SnmpAddress.Describe(_endPoint)}' is unresolved — a resolving policy must run before it is used");
    /// <summary>The non-throwing form of <see cref="ResolvedEndPoint"/> (the BCL's Try* shape): the address a
    /// channel sends to, or <see langword="false"/> for a named endpoint no resolving policy has run on yet.</summary>
    public bool TryGetResolvedEndPoint([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out IPEndPoint? endPoint)
    {
        endPoint = Destination is { } endpoint ? Snapshot(endpoint) : null;
        return endPoint is not null;
    }
    /// <summary>
    /// The target's name — the key it is looked up by in the environment (<c>env.Targets["core-sw1"]</c>).
    /// Defaults to the endpoint string (<c>"10.0.0.5:161"</c>) so every target is addressable unnamed.
    /// </summary>
    public string Name { get => _name ?? SnmpAddress.Describe(_endPoint); init => _name = value; }
    /// <summary>
    /// Protocol version: SNMPv3 when a <see cref="User"/> is given and no version is, as a configuration row with a
    /// user is (a community message carries no user, so a user beside v2c could only be a version nobody wrote);
    /// SNMPv2c otherwise.
    /// </summary>
    public SnmpVersion Version { get => _version ?? (User is null ? SnmpVersion.V2c : SnmpVersion.V3); init => _version = value; }

    private readonly SnmpVersion? _version;
    /// <summary>The v1/v2c community string — a shared secret held encrypted in memory (see
    /// <see cref="ProtectedSecret"/>); a string assigns implicitly.</summary>
    [Secret]
    public ProtectedSecret Community { get; init; } = "public";
    /// <summary>Per-attempt response timeout.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(5);
    /// <summary>Retransmit attempts after the first send (same request-id, per RFC 3413).</summary>
    public int Retries { get; init; } = 2;

    /// <summary>
    /// How many successors each GETBULK step of a walk asks for — GETBULK's max-repetitions (RFC 3416 §4.2.3),
    /// 25 by default. A walk halves it, for the rest of the walk, when the agent answers <c>tooBig</c>; a v1
    /// walk has no GETBULK and steps with GETNEXT, one object at a time.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">Less than one: a page of nothing walks nowhere.</exception>
    public int MaxRepetitions
    {
        get => _maxRepetitions;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            _maxRepetitions = value;
        }
    }

    private readonly int _maxRepetitions = 25;

    /// <summary>
    /// How many objects one walk of this target may read; a million by default. A walk that reaches it stops
    /// with an <c>SnmpProtocolException</c> saying it was cut short, after the rows already read.
    /// </summary>
    /// <remarks>
    /// The agent decides when a walk ends, and a broken or hostile one never does: the object identifiers
    /// under any subtree are, for this purpose, without end. A table read collects its walk before it returns,
    /// so without a bound the peer chooses how much memory the manager spends.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">Less than one: a walk of nothing reads nothing.</exception>
    public int MaxWalkRows
    {
        get => _maxWalkRows;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            _maxWalkRows = value;
        }
    }

    private readonly int _maxWalkRows = 1_000_000;

    /// <summary>The USM user, required when <see cref="Version"/> is <see cref="SnmpVersion.V3"/>.</summary>
    public UsmUser? User { get; init; }

    /// <summary>
    /// <b>What this device is, in words a configuration chose.</b> Key/value labels carried on the target itself —
    /// <c>site=dc-a</c>, <c>role=core</c>, <c>poe</c> — so that selecting a class of device needs no new
    /// property for every way a fleet might be divided. Empty by default; a device says nothing about itself
    /// until someone says it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Key/value rather than bare labels because that is the shape every platform an operator already knows
    /// gives the same idea: Azure resource tags, Kubernetes labels, Azure Resource Graph's
    /// <c>where tags.environment == 'internal'</c>. A key lets a value change without a rename, and reads as
    /// the question it answers. A label with nothing to say beside its name — <c>poe</c> — is a key with an
    /// empty value, which is how Azure spells it too.
    /// </para>
    /// <para>
    /// Ordinal keys, because these are identifiers an operator typed on both sides; folding case would make
    /// <c>Site</c> and <c>site</c> one key in one configuration and two in another. In a predicate,
    /// <see cref="Tag"/> reads a value without throwing for a device that lacks the key, and
    /// <c>Tags.ContainsKey</c> asks whether a label is there at all.
    /// </para>
    /// </remarks>
    public ImmutableDictionary<string, string> Tags
    {
        get;
        init => field = (value ?? throw new ArgumentNullException(nameof(value))).WithComparers(StringComparer.Ordinal, StringComparer.Ordinal);
    } = None;

    /// <summary>
    /// <b>What the device said it is</b> — its <c>sysObjectID</c> and the modules its <c>sysORTable</c> lists —
    /// once it has been asked (<c>IdentifyAsync</c>); <see langword="null"/> until then. A condition reads it
    /// through <see cref="Implements"/>, <see cref="Vendor"/> and <see cref="Model"/>.
    /// </summary>
    public SnmpDeviceIdentity? Identity { get; init; }

    /// <summary>
    /// Whether the device said it implements <paramref name="module"/>: a module (<c>IF-MIB</c>, <c>LLDP-MIB</c>), or a group or
    /// compliance (<c>ifCompliance3</c>) its <c>sysORTable</c> claims; false until it has been identified.
    /// </summary>
    /// <param name="module">The module's, group's or compliance's name.</param>
    public bool Implements(string module)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(module);
        return Identity?.Implements(module) == true;
    }

    /// <summary>The vendor its <c>sysObjectID</c> names, when the corpus knows the enterprise; <see langword="null"/> until identified.</summary>
    public string? Vendor => Identity?.Vendor;

    /// <summary>What its <c>sysObjectID</c> names — the product, as the corpus spells it; <see langword="null"/> until identified.</summary>
    public string? Model => Identity?.Model;

    // One instance, not one per target: an estate of two thousand devices that names no label at all should
    // allocate no dictionaries at all.
    private static readonly ImmutableDictionary<string, string> None = ImmutableDictionary<string, string>.Empty.WithComparers(StringComparer.Ordinal);

    /// <summary>
    /// The value of a tag, or <see langword="null"/> when the device does not carry the key — so a predicate
    /// can say <c>Tag("site") == "dc-a"</c> over a fleet where most devices have no <c>site</c> at all,
    /// which an indexer would answer by throwing.
    /// </summary>
    /// <param name="key">The tag's key.</param>
    public string? Tag(string key) => Tags.TryGetValue(key ?? throw new ArgumentNullException(nameof(key)), out string? value) ? value : null;

    /// <summary>
    /// Whether the device's address falls in <paramref name="network"/>, in CIDR notation — so a condition can
    /// say <c>In("10.0.0.0/8")</c>. A device addressed by a name nothing has resolved yet has no address to
    /// judge and is not in any network; a network that is not one is a configuration fault, said as such.
    /// </summary>
    /// <param name="network">The network: <c>10.0.0.0/8</c>, <c>::1/128</c>.</param>
    /// <exception cref="FormatException"><paramref name="network"/> is not a network in CIDR notation.</exception>
    public bool In(string network)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(network);
        if (!System.Net.IPNetwork.TryParse(network, out System.Net.IPNetwork parsed))
            throw new FormatException($"'{network}' is not a network in CIDR notation, as 10.0.0.0/8 is");
        return Destination is { } endpoint && parsed.Contains(endpoint.Address);
    }

    /// <summary>
    /// <b>A target IS its values.</b> Two targets with the same endpoint, version, credential and timing are
    /// the same target — declared twice in code, or once in code and once in a file, it is one target and the
    /// environment holds it once. Two that differ in any of those are different targets even under one
    /// <see cref="Name"/> (a second credential profile against the same agent, a second interface on the same
    /// host), and <c>env["name"]</c> is the scope of every one of them: the name is a label, not the identity.
    /// <para>
    /// Written out rather than synthesized because record equality compares FIELDS, and <see cref="Name"/> has
    /// a backing field with a fallback (<c>_name ?? Describe(EndPoint)</c>) — so the synthesized equality made
    /// a target with its name left to default unequal to the identical one whose name was typed out as the
    /// endpoint string. Equality compares the <b>property</b>, so the default and the explicit spelling are
    /// one target. Every member is value-comparable: <see cref="System.Net.IPEndPoint"/>/<see cref="System.Net.DnsEndPoint"/>
    /// override equality, <see cref="ProtectedSecret"/> compares by keyed fingerprint (never plaintext), and
    /// <see cref="UsmUser"/> is a record of the same kinds of member.
    /// </para>
    /// </summary>
    /// <param name="other">The target to compare with.</param>
    public bool Equals(SnmpTarget? other)
        => other is not null
           && string.Equals(Name, other.Name, StringComparison.Ordinal)
           && Equals(_endPoint, other._endPoint)
           && Equals(_resolved, other._resolved)
           && Version == other.Version
           && Community == other.Community
           && Timeout == other.Timeout
           && Retries == other.Retries
           && MaxRepetitions == other.MaxRepetitions
           && MaxWalkRows == other.MaxWalkRows
           && Equals(User, other.User)
           && Equals(Identity, other.Identity)
           && Tags.Count == other.Tags.Count && Tags.All(pair => other.Tags.TryGetValue(pair.Key, out string? value) && string.Equals(pair.Value, value, StringComparison.Ordinal));

    /// <inheritdoc/>
    public override int GetHashCode()
        => HashCode.Combine(
            HashCode.Combine(Name, _endPoint, _resolved, Version, Community, Timeout, Retries, User),
            HashCode.Combine(MaxRepetitions, MaxWalkRows),
            // Order-independent, because a dictionary has none: two targets tagged the same in different
            // orders are equal, so they must hash alike or a dictionary keyed by target loses one of them.
            Tags.Aggregate(0, static (all, pair) => all ^ HashCode.Combine(StringComparer.Ordinal.GetHashCode(pair.Key), StringComparer.Ordinal.GetHashCode(pair.Value))), Identity?.GetHashCode() ?? 0);

    // The synthesized PrintMembers enumerates every public property, including ResolvedEndPoint — a getter
    // that throws for an unresolved name — so ToString on an unresolved target threw, in the middle of the
    // log line or exception message that wanted to name it. ToString never throws (FDG); this prints the
    // stored state only. Community is a ProtectedSecret and renders redacted on its own.
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("Name = ").Append(Name)
            .Append(", EndPoint = ").Append(SnmpAddress.Describe(_endPoint))
            .Append(", Resolved = ").Append(_resolved?.ToString() ?? "null")
            .Append(", Version = ").Append(Version)
            .Append(", Community = ").Append(Community)
            .Append(", Timeout = ").Append(Timeout)
            .Append(", Retries = ").Append(Retries)
            .Append(", MaxRepetitions = ").Append(MaxRepetitions)
            .Append(", MaxWalkRows = ").Append(MaxWalkRows)
            .Append(", User = ").Append(User?.ToString() ?? "null")
            // Ordered here and nowhere else: the set has no order, so printing it in whatever order it
            // happens to iterate would make one target's ToString differ from an identical target's.
            .Append(", Tags = [").AppendJoin(", ", Tags.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(static pair => pair.Value.Length == 0 ? pair.Key : $"{pair.Key}={pair.Value}")).Append(']');
        return true;
    }
}

/// <summary>
/// A <b>stream</b> policy: what a stream does with its ITEMS when consumers fall behind — the trap receiver's
/// notifications, the watcher's batches, the agent's inbound requests. Every Fathom stream takes one at the
/// place it is configured, so the loss/latency/memory trade is an operator's declared decision, never a
/// constant baked into the SDK.
/// <para>
/// It is not a <i>byte</i>-buffer policy, which is why it is not called one: the byte buffers live inside the
/// codecs, are <see cref="System.Buffers.ArrayPool{T}"/>-managed, and have no policy type at all. What this
/// shapes is a <see cref="Channel{T}"/> of decoded items.
/// </para>
/// <para>
/// <b>Lossless by default.</b> <see cref="Wait"/> keeps everything and slows the producer (backpressure), and is a
/// notification receiver's default; <see cref="Unbounded"/> keeps everything and lets the backlog grow, so it is opt-in
/// wherever the producer is someone else, as an unauthenticated trap sender is. The
/// <see cref="DropOldest"/>/<see cref="DropNewest"/> modes discard received data, so they are opt-in and
/// their consumers report what they discarded — lossy is a legitimate choice, silently lossy is not.
/// </para>
/// </summary>
public sealed record FathomStreamPolicy
{
    private FathomStreamPolicy()
    {
    }

    /// <summary>The buffer's capacity in items, or <see langword="null"/> for unbounded.</summary>
    public int? Capacity { get; private init; }

    /// <summary>What a full bounded buffer does — the BCL's own vocabulary (<see cref="BoundedChannelFullMode"/>).</summary>
    public BoundedChannelFullMode WhenFull { get; private init; } = BoundedChannelFullMode.Wait;

    /// <summary>Whether this policy can discard data (true only for the explicit drop modes).</summary>
    public bool IsLossy => Capacity is not null && WhenFull is not BoundedChannelFullMode.Wait;

    /// <summary>Keep everything; the backlog grows with memory. Opt-in: whoever produces faster than the reader reads sets how much.</summary>
    public static FathomStreamPolicy Unbounded { get; } = new();

    /// <summary>Bound the buffer and slow the producer when it is full (backpressure) — lossless.</summary>
    /// <param name="capacity">The buffer depth in items.</param>
    public static FathomStreamPolicy Wait(int capacity) => Bounded(capacity, BoundedChannelFullMode.Wait);

    /// <summary>Bound the buffer and discard the <b>oldest</b> buffered item when it is full — newest data wins.</summary>
    /// <param name="capacity">The buffer depth in items.</param>
    public static FathomStreamPolicy DropOldest(int capacity) => Bounded(capacity, BoundedChannelFullMode.DropOldest);

    /// <summary>Bound the buffer and discard the <b>arriving</b> item when it is full — the existing backlog wins.</summary>
    /// <param name="capacity">The buffer depth in items.</param>
    public static FathomStreamPolicy DropNewest(int capacity) => Bounded(capacity, BoundedChannelFullMode.DropWrite);

    private static FathomStreamPolicy Bounded(int capacity, BoundedChannelFullMode mode)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        return new FathomStreamPolicy { Capacity = capacity, WhenFull = mode };
    }

    /// <inheritdoc/>
    public override string ToString() => Capacity is null ? "Unbounded" : $"{WhenFull}({Capacity})";
}

/// <summary>A USM user configuration (passphrases; keys are localized to the discovered engine).</summary>
public sealed record UsmUser
{
    /// <summary>The USM user name.</summary>
    public required string UserName { get; init; }
    /// <summary>Authentication protocol (None = noAuth).</summary>
    public AuthProtocol Auth { get; init; } = AuthProtocol.None;
    /// <summary>The authentication passphrase (localized per engine) — a secret held encrypted in memory
    /// (see <see cref="ProtectedSecret"/>); a string assigns implicitly, absent is <see cref="ProtectedSecret.None"/>.</summary>
    [Secret]
    public ProtectedSecret AuthPassword { get; init; }
    /// <summary>Privacy protocol (None = noPriv; requires Auth).</summary>
    public PrivProtocol Priv { get; init; } = PrivProtocol.None;
    /// <summary>The privacy passphrase (localized per engine) — a secret held encrypted in memory
    /// (see <see cref="ProtectedSecret"/>); a string assigns implicitly, absent is <see cref="ProtectedSecret.None"/>.</summary>
    [Secret]
    public ProtectedSecret PrivPassword { get; init; }
    /// <summary>The context name.</summary>
    public string ContextName { get; init; } = string.Empty;

    /// <summary>
    /// <b>The authoritative engine's identity, as hex, when it is already known</b> — RFC 3414's
    /// <c>usmUserEngineID</c>, the half of a user's key that is not the name (Net-SNMP's <c>-e</c>). Given, a
    /// manager localizes the keys to it and sends at once rather than discovering it first; empty (the default),
    /// the engine is discovered (RFC 3414 §4).
    /// </summary>
    public string EngineId { get; init; } = string.Empty;

    /// <summary>The <see cref="EngineId"/> as octets; empty when none is given.</summary>
    /// <exception cref="ArgumentException">It is not hex, or is not the 5 to 32 octets RFC 3411's SnmpEngineID is.</exception>
    public byte[] EngineIdOctets()
    {
        if (string.IsNullOrEmpty(EngineId)) return [];
        string text = EngineId.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? EngineId[2..] : EngineId;
        byte[] octets;
        try { octets = Convert.FromHexString(text); }
        catch (FormatException failure)
        {
            throw new ArgumentException($"USM user '{UserName}': EngineId '{EngineId}' is not hex", nameof(EngineId), failure);
        }

        return octets.Length is >= 5 and <= 32
            ? octets
            : throw new ArgumentException($"USM user '{UserName}': EngineId is {octets.Length} octet(s); RFC 3411's SnmpEngineID is 5 to 32", nameof(EngineId));
    }

    /// <summary>
    /// <b>The authentication key, as hex — RFC 3414 §2.6's Ku, the engine-independent digest of the
    /// passphrase.</b> Given instead of <see cref="AuthPassword"/>, so a secret store holds something that
    /// talks SNMP as this user without holding the passphrase a person may have reused elsewhere. The
    /// per-engine localisation is the same either way.
    /// </summary>
    [Secret]
    public ProtectedSecret AuthKey { get; init; }

    /// <summary>The privacy key, as hex: the privacy passphrase's Ku, expanded under <see cref="Auth"/>'s hash.</summary>
    [Secret]
    public ProtectedSecret PrivKey { get; init; }

    /// <summary>This user's authentication key, localised to an engine — from the key when it has one, from the passphrase otherwise.</summary>
    /// <param name="engineId">The authoritative engine's identity.</param>
    public byte[] LocalizedAuthKey(ReadOnlySpan<byte> engineId)
    {
        if (Auth is AuthProtocol.None) return [];
        if (AuthKey.IsEmpty) return UsmCrypto.PasswordToKey(Auth, AuthPassword, engineId);
        byte[] ku = Hex(AuthKey, nameof(AuthKey));
        try { return UsmCrypto.LocalizeAuthKey(Auth, ku, engineId); }
        finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(ku); }
    }

    /// <summary>This user's privacy key, localised and extended to the protocol's length.</summary>
    /// <param name="engineId">The authoritative engine's identity.</param>
    public byte[] LocalizedPrivKey(ReadOnlySpan<byte> engineId)
    {
        if (Priv is PrivProtocol.None) return [];
        if (PrivKey.IsEmpty) return UsmCrypto.DerivePrivKey(Auth, Priv, PrivPassword, engineId);
        byte[] ku = Hex(PrivKey, nameof(PrivKey));
        try { return UsmCrypto.DerivePrivKeyFromKu(Auth, Priv, ku, engineId); }
        finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(ku); }
    }

    /// <summary>
    /// This user's engine-independent keys (RFC 3414 §2.6's Ku), expanded once — the 1 MB step — so a party
    /// that meets the user under many engines localizes per engine cheaply: a trap receiver, which meets it
    /// under every sender's engine ID, real or forged.
    /// </summary>
    internal UsmUserKeys ExpandKeys()
    {
        byte[] authKu = Auth is AuthProtocol.None ? []
            : AuthKey.IsEmpty ? UsmCrypto.ExpandKu(Auth, AuthPassword) : Hex(AuthKey, nameof(AuthKey));
        byte[] privKu = Priv is PrivProtocol.None ? []
            : PrivKey.IsEmpty ? UsmCrypto.ExpandKu(Auth, PrivPassword) : Hex(PrivKey, nameof(PrivKey));
        return new UsmUserKeys(this, authKu, privKu);
    }

    private byte[] Hex(ProtectedSecret secret, string which)
    {
        string text = secret.Reveal();
        try { return Convert.FromHexString(text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? text[2..] : text); }
        catch (FormatException failure)
        {
            throw new ArgumentException($"USM user '{UserName}': {which} is not hex; a key is the digest RFC 3414 §2.6 calls Ku, written as hex", which, failure);
        }
    }

    /// <summary>
    /// Check that this credential describes a security level RFC 3414 actually has, throwing where it was
    /// written rather than at the first exchange.
    /// <para>
    /// The agent-side builder (<c>UsmUserSpec</c>) has always done this at materialization. A client target
    /// carries a <see cref="UsmUser"/> built by object initializer instead — which is what the v3 examples
    /// show — so the same mistakes reached the wire, where they do not fail cleanly: privacy without
    /// authentication is illegal msgFlags (RFC 3412 §7.2) and the far end drops the datagram, and a missing
    /// passphrase derives a key from nothing and fails authentication. Both arrive as a timeout, which is
    /// indistinguishable from a firewall.
    /// </para>
    /// <para>
    /// And a level this host can speak. A protocol built on a primitive the host's cryptography provider
    /// withholds — MD5 and DES, under a FIPS-validated provider — is refused here, naming the user and the
    /// protocol, rather than met as the provider's own exception from inside the first key derivation.
    /// </para>
    /// <para>Cross-property, so it cannot live in an <c>init</c> accessor: the order those run in is not defined.</para>
    /// </summary>
    /// <param name="parameterName">The parameter to name in the exception, for a caller-shaped message.</param>
    /// <exception cref="ArgumentException">
    /// The combination is not a valid USM security level, or names a protocol this host's cryptography does not offer.
    /// </exception>
    public void Validate(string? parameterName = null) => Validate(parameterName, UsmPrimitives.Host);

    /// <summary><see cref="Validate(string)"/>, against what a given host's cryptography offers.</summary>
    /// <param name="parameterName">The parameter to name in the exception.</param>
    /// <param name="host">What the host offers of the primitives the protocols are built on.</param>
    internal void Validate(string? parameterName, UsmPrimitives host)
    {
        if (string.IsNullOrEmpty(UserName))
            throw new ArgumentException("a USM user needs a name; the empty name is reserved for engine-ID discovery (RFC 3414 §2.4)", parameterName);

        // RFC 3414 §3.1: the three levels are noAuthNoPriv, authNoPriv and authPriv. There is no fourth.
        if (Priv != PrivProtocol.None && Auth == AuthProtocol.None)
            throw new ArgumentException(
                $"USM user '{UserName}': Priv is set to {Priv} but Auth is None, and RFC 3414 has no priv-without-auth security level", parameterName);

        if (!host.Supports(Auth))
            throw new ArgumentException(
                $"USM user '{UserName}': Auth is {Auth}, built on {UsmCrypto.HashOf(Auth).Name}, which this host's cryptography provider does not offer "
                + "(a FIPS-validated provider withholds MD5); use an HMAC-SHA-2 protocol (RFC 7860)", parameterName);

        if (!host.Supports(Priv))
            throw new ArgumentException(
                $"USM user '{UserName}': Priv is {Priv}, and this host's cryptography provider does not offer DES "
                + "(a FIPS-validated provider withholds it); use an AES protocol (RFC 3826)", parameterName);

        if (Auth != AuthProtocol.None && AuthPassword.IsEmpty && AuthKey.IsEmpty)
            throw new ArgumentException(
                $"USM user '{UserName}': Auth is {Auth} but neither AuthPassword nor AuthKey is set — a localized key has nothing to derive from", parameterName);

        if (Priv != PrivProtocol.None && PrivPassword.IsEmpty && PrivKey.IsEmpty)
            throw new ArgumentException(
                $"USM user '{UserName}': Priv is {Priv} but neither PrivPassword nor PrivKey is set — a localized key has nothing to derive from", parameterName);

        // A passphrase nothing will use is a level nobody asked for: whoever wrote it meant to be authenticated, or
        // encrypted, and would be sent in clear without a word.
        RequireProtocol(Auth == AuthProtocol.None, AuthPassword, nameof(AuthPassword), AuthKey, nameof(AuthKey), nameof(Auth), "authenticated", "HmacSha256");
        RequireProtocol(Priv == PrivProtocol.None, PrivPassword, nameof(PrivPassword), PrivKey, nameof(PrivKey), nameof(Priv), "encrypted", "Aes128");

        // RFC 3414 §11.2: a passphrase is at least eight octets. Net-SNMP refuses a shorter one locally; sent,
        // it fails at the agent as a wrong digest, or as silence -- never as what it is. The length, never the text.
        RequirePassphrase(AuthPassword, nameof(AuthPassword), parameterName);
        RequirePassphrase(PrivPassword, nameof(PrivPassword), parameterName);

        // An authentication key is the digest RFC 3414 §2.6 calls Ku, so it is exactly as long as the hash's
        // digest; anything else localizes to a key no engine holds. (A privacy key is not held to that: tools
        // hand it over at the auth digest's length or at the cipher's, and both localize.)
        if (Auth != AuthProtocol.None) RequireKey(AuthKey, nameof(AuthKey), parameterName);

        _ = EngineIdOctets();

        void RequireProtocol(bool none, ProtectedSecret password, string passwordName, ProtectedSecret key, string keyName, string protocol, string what, string example)
        {
            if (none && (!password.IsEmpty || !key.IsEmpty))
                throw new ArgumentException(
                    $"USM user '{UserName}': {(password.IsEmpty ? keyName : passwordName)} is set but {protocol} is None, so nothing would be {what}; "
                    + $"say {protocol} ({example}), or leave the {(password.IsEmpty ? "key" : "passphrase")} out", parameterName);
        }
    }

    /// <summary>The fewest octets RFC 3414 §11.2 allows a passphrase.</summary>
    public const int MinimumPassphraseLength = 8;

    private void RequirePassphrase(ProtectedSecret passphrase, string which, string? parameterName)
    {
        if (passphrase.IsEmpty) return;
        byte[] octets = passphrase.RevealBytes();
        int length = octets.Length;
        System.Security.Cryptography.CryptographicOperations.ZeroMemory(octets);
        if (length < MinimumPassphraseLength)
            throw new ArgumentException(
                $"USM user '{UserName}': {which} is {length} octet(s); RFC 3414 §11.2 requires at least {MinimumPassphraseLength}", parameterName);
    }

    private void RequireKey(ProtectedSecret key, string which, string? parameterName)
    {
        if (key.IsEmpty) return;
        byte[] octets = Hex(key, which);
        int length = octets.Length;
        System.Security.Cryptography.CryptographicOperations.ZeroMemory(octets);
        int expected = UsmCrypto.KeyLength(Auth);
        if (length != expected)
            throw new ArgumentException(
                $"USM user '{UserName}': {which} is {length} octet(s), but a key under {Auth} is the {expected}-octet digest RFC 3414 §2.6 calls Ku ({expected * 2} hex digits)", parameterName);
    }
}

/// <summary>
/// A user's expanded keys (Ku), held to be localized to whichever engine a message names — see
/// <see cref="UsmUser.ExpandKeys"/>. Working key material, read concurrently; reclaimed by the GC like the
/// engine's localized keys, never zeroed under a reader.
/// </summary>
internal sealed class UsmUserKeys(UsmUser user, byte[] authKu, byte[] privKu)
{
    /// <summary>The user these keys belong to, as it stood when they were expanded.</summary>
    public UsmUser User { get; } = user;

    /// <summary>
    /// The credentials localized to <paramref name="engineId"/>: the authentication key now, a couple of
    /// hashes, and the privacy key when it is first read. The engine ID is whatever a datagram named, before
    /// anything has verified it, and the Reeder extension re-expands the localized privacy key — the megabyte
    /// step, which no engine-independent cache can spare — so that key waits for the message to authenticate
    /// (RFC 3414 §3.2: step 6, then step 8) rather than being bought by every forgery that names a known user.
    /// </summary>
    /// <param name="engineId">The authoritative engine the message names.</param>
    public UsmCredentials Localize(ReadOnlySpan<byte> engineId)
    {
        // The span is the datagram's; the derivation may run after this call returns, over its own copy.
        byte[] engine = engineId.ToArray();
        return new()
        {
            UserName = User.UserName,
            Auth = User.Auth,
            AuthKey = UsmCrypto.LocalizeAuthKey(User.Auth, authKu, engine),
            Priv = User.Priv,
            PrivKeyDerivation = User.Priv is PrivProtocol.None
                ? null
                : new Lazy<byte[]>(() => UsmCrypto.DerivePrivKeyFromKu(User.Auth, User.Priv, privKu, engine)),
        };
    }
}

/// <summary>
/// <b>What a device said it is.</b> RFC 3418's <c>system</c> group names the product (<c>sysObjectID</c>)
/// and <c>sysORTable</c> lists the modules the agent implements — a device describes itself before anything
/// is walked, and this is that description, read once and carried on the target.
/// </summary>
/// <param name="ObjectId">Its <c>sysObjectID</c>: the vendor's product registration.</param>
/// <param name="Model">What <see cref="ObjectId"/> names, as the corpus spells it — or the dotted OID when the corpus does not know it.</param>
/// <param name="Vendor">The enterprise <see cref="ObjectId"/> sits under, by name when the corpus knows it.</param>
/// <param name="Enterprise">The enterprise number (<c>1.3.6.1.4.1.N</c>), when <see cref="ObjectId"/> is registered under one.</param>
/// <param name="Description">Its <c>sysDescr</c>.</param>
/// <param name="Modules">The modules its <c>sysORTable</c> names that the corpus knows, by name (<c>IF-MIB</c>).</param>
/// <param name="Capabilities">Every <c>sysORID</c> it listed, known to the corpus or not, with its <c>sysORDescr</c>.</param>
public sealed record SnmpDeviceIdentity(
    Oid ObjectId,
    string Model,
    string? Vendor,
    uint? Enterprise,
    string? Description,
    ImmutableSortedSet<string> Modules,
    ImmutableArray<(Oid Id, string Description)> Capabilities)
{
    /// <summary>Whether the device said it implements <paramref name="module"/>.</summary>
    /// <param name="module">The module's name.</param>
    public bool Implements(string module)
    {
        ArgumentNullException.ThrowIfNull(module);
        return Modules.Contains(module) || Conformance.Contains(module);
    }

    /// <summary>
    /// The groups and compliances (RFC 2580) the device claims, by name: each its <c>sysORTable</c> registers, the groups
    /// a claimed compliance mandates, and every one of a module whose identity it lists. What <see cref="Implements"/>
    /// reads beside <see cref="Modules"/>, so a policy can say <c>Implements("ifCompliance3")</c>.
    /// </summary>
    public ImmutableSortedSet<string> Conformance { get; init; } = ImmutableSortedSet<string>.Empty.WithComparer(StringComparer.Ordinal);

    /// <summary>
    /// The objects the device says it does not implement, by name: each a VARIATION with <c>ACCESS not-implemented</c>
    /// in an AGENT-CAPABILITIES statement its <c>sysORTable</c> registers (RFC 2580 §6.5.2.3). A group the statement
    /// INCLUDES is still claimed; these objects of it are the exceptions, so nothing need ask the device for them.
    /// </summary>
    public ImmutableSortedSet<string> NotImplemented { get; init; } = ImmutableSortedSet<string>.Empty.WithComparer(StringComparer.Ordinal);

    /// <inheritdoc/>
    public bool Equals(SnmpDeviceIdentity? other)
        => other is not null
           && ObjectId.Equals(other.ObjectId)
           && string.Equals(Model, other.Model, StringComparison.Ordinal)
           && string.Equals(Vendor, other.Vendor, StringComparison.Ordinal)
           && Enterprise == other.Enterprise
           && string.Equals(Description, other.Description, StringComparison.Ordinal)
           && Modules.SetEquals(other.Modules)
           && Conformance.SetEquals(other.Conformance)
           && NotImplemented.SetEquals(other.NotImplemented)
           && Capabilities.SequenceEqual(other.Capabilities);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(ObjectId, Model, Modules.Count, Capabilities.Length);

    /// <inheritdoc/>
    public override string ToString() => $"{Model}{(Vendor is null ? "" : $" ({Vendor})")}: {string.Join(", ", Modules)}";
}
