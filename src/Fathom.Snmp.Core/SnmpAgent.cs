// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Frozen;
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>An agent serving a variable set.</b> Serving is reading backwards: the same four verbs a channel asks,
/// answered from a set of variables — so a device captured with a snapshot can be served straight back,
/// which is what makes simulation and proxying possible without a second model of anything.
/// </summary>
/// <remarks>
/// <para>
/// The RFC's dialect differences are the agent's to know, not a caller's. A missing object is
/// <c>noSuchObject</c> per varbind at v2c and a request-wide <c>noSuchName</c> at v1, because v1 has no
/// exception values; a GETNEXT past the end is <c>endOfMibView</c>; a write to an object the set does not
/// hold is <c>notWritable</c> rather than a silent create; a table row is made and unmade by its <c>RowStatus</c>.
/// </para>
/// <para>
/// <b>A wrong community gets no answer at all.</b> Replying — even with an error — confirms the port is an
/// agent and turns a guess into a probe, which is why a real agent stays silent and this one does too.
/// </para>
/// <para>
/// <b>Reading and writing are granted separately</b>, as net-snmp's <c>rocommunity</c> and <c>rwcommunity</c>
/// are. The community answers reads (anyone, when it is <see langword="null"/>); only the write community — or
/// a write view an access-control layer above granted (<see cref="SnmpRequestContext.WriteView"/>) — may SET.
/// With neither, a SET is refused as a principal with no write view is: <c>authorizationError(16)</c>, index 0
/// (RFC 3415 §3.2 <c>noSuchView</c>, answered per RFC 3413 §3.2(5)); a v1 peer hears <c>noSuchName(2)</c>
/// naming the binding (RFC 3584 §4.4, RFC 1157 §4.1.5). A USM principal (security model 3) arrives already
/// vetted by the engine, at the level its user was provisioned for, and may read; it may write only when it is
/// one of the write users — net-snmp's <c>rouser</c> is the default and <c>rwuser</c> the grant.
/// </para>
/// </remarks>
public sealed partial class SnmpAgent : ISnmpStagingAgent
{
    bool ISnmpStagingAgent.CanStage => true;

    private readonly SnmpTwin _twin;
    private readonly string? _community;
    private readonly string? _writeCommunity;
    private readonly FrozenSet<string> _writeUsers;

    /// <summary>An agent answering from a twin — the sink whose state is the latest sample per object.</summary>
    /// <param name="twin">What it serves; fed by whatever feeds it, before and after the socket opens.</param>
    /// <param name="community">The community it answers reads from; anyone when <see langword="null"/>.</param>
    /// <param name="writeCommunity">
    /// The community whose SET it applies — net-snmp's <c>rwcommunity</c>, which may also read. No community
    /// writes when <see langword="null"/>: a lab that wants writes names its community here as well.
    /// </param>
    /// <param name="writeUsers">
    /// The USM users whose SET it applies — net-snmp's <c>rwuser</c>. Every other user the engine serves
    /// reads and is refused a write; no user writes when <see langword="null"/>.
    /// </param>
    public SnmpAgent(SnmpTwin twin, string? community = null, string? writeCommunity = null, IEnumerable<string>? writeUsers = null)
    {
        _twin = twin ?? throw new ArgumentNullException(nameof(twin));
        _community = community;
        _writeCommunity = writeCommunity;
        // A user name is a key (RFC 3414 §2.4: compared octet for octet), so the grant is a set keyed ordinally.
        _writeUsers = writeUsers?.ToFrozenSet(StringComparer.Ordinal) ?? FrozenSet<string>.Empty;
    }

    /// <summary>An agent answering from a value set: a captured device served as a simulator.</summary>
    /// <param name="values">What it serves to begin with; a set on it changes what it serves after.</param>
    /// <param name="community">The community it answers reads from; anyone when <see langword="null"/>.</param>
    /// <param name="writeCommunity">
    /// The community whose SET it applies, which may also read; no community writes when <see langword="null"/>.
    /// </param>
    /// <param name="writeUsers">The USM users whose SET it applies; no user writes when <see langword="null"/>.</param>
    public SnmpAgent(SnmpVariableSet values, string? community = null, string? writeCommunity = null, IEnumerable<string>? writeUsers = null)
        : this(SnmpTwin.From(values ?? throw new ArgumentNullException(nameof(values))), community, writeCommunity, writeUsers)
    {
    }

    /// <summary>The twin it answers from.</summary>
    public SnmpTwin Twin => _twin;

    /// <summary>
    /// How many bindings one request may name (2,000 by default). GETBULK returns a prefix at the limit. Other requests are answered
    /// <c>tooBig</c> without being resolved, which is what tells a manager to ask for less at a time.
    /// </summary>
    /// <remarks>
    /// A count beside the size the transport already bounds, as a server limits header count beside header
    /// octets: one 64 KB datagram carries about nine thousand minimal bindings, and each is a search of the twin
    /// through the requester's view.
    /// </remarks>
    public int MaxVarbindsPerRequest
    {
        get;
        init => field = value > 0 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "A request names at least one binding.");
    } = 2000;

    /// <summary>What the agent currently holds — the served state as it now stands.</summary>
    public SnmpVariableSet Values => _twin.Values;

    /// <inheritdoc/>
    public ValueTask<SnmpMessage?> HandleAsync(
        SnmpMessage request, SnmpRequestContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        // Silence, not an error. See the remarks: an error would confirm what a scanner is guessing at.
        if (!Accepts(context)) return ValueTask.FromResult<SnmpMessage?>(null);
        if (context.SecurityModel == TsmCodec.SecurityModel && !context.ContextEngineId.IsEmpty
            && !context.ContextEngineId.Span.SequenceEqual(TsmCodec.LocalEngineId.Span)
            && (context.LocalEngine is null || !context.ContextEngineId.Span.SequenceEqual(context.LocalEngine.EngineId.Span)))
            return ValueTask.FromResult<SnmpMessage?>(null);

        // One read view, composed once, honoured by every verb. See InView: the version is a property of
        // what the requester can see, not a parameter three verbs have to remember to take.
        SnmpTwin.Revision snapshot = SnmpEngineAgent.Include(_twin.Current, request.Pdu, context);
        SnmpRequestContext seen = context with { ReadView = InView(request.Version, context.ReadView, snapshot) };

        Pdu answer = request.Pdu.Type switch
        {
            PduType.GetRequest or PduType.GetNextRequest or PduType.SetRequest
                when request.Pdu.Varbinds.Count > MaxVarbindsPerRequest => TooBig(request.Pdu),
            PduType.GetRequest => Get(request.Pdu, request.Version, seen, snapshot),
            PduType.GetNextRequest => Next(request.Pdu, seen, snapshot),

            // RFC 3416 defines GETBULK for v2c and later; RFC 1157 has no such PDU, so a v1 peer sending one
            // is not speaking v1. Refused here because the dispatcher is where the version lives. `genErr`
            // rather than silence: the sender is a peer that got its own version wrong, not a prober, and an
            // answer is what tells it so.
            PduType.GetBulkRequest => request.Version == SnmpVersion.V1
                ? request.Pdu with { Status = SnmpErrorStatus.GenErr, ErrorIndex = 0 }
                : Bulk(request.Pdu, seen, snapshot),
            PduType.SetRequest => Set(request.Pdu, context, cancellationToken),

            // A response or a report arriving at an agent is not a request. Dropping is the RFC's own
            // answer, and answering would make two agents pointed at each other into a packet loop.
            _ => null!,
        };

        return ValueTask.FromResult<SnmpMessage?>(
            answer is null ? null : request with { Pdu = ForVersion(answer, request.Version, request.Pdu) with { Type = PduType.Response } });
    }

    /// <summary>
    /// Whether this principal may be answered. A USM request arrives already vetted — the engine checked it
    /// before the scoped PDU was ever readable — and RFC 3415's com2sec mapping means an access-control
    /// decorator above may also have accepted a community this agent has never heard of.
    /// </summary>
    private bool Accepts(SnmpRequestContext context)
        => _community is null
        || context.SecurityModel == 3
        || context.PrincipalVetted
        || string.Equals(context.SecurityName, _community, StringComparison.Ordinal)
        || IsWriteCommunity(context);   // rwcommunity implies read

    /// <summary>Whether a community-model request carries this agent's write community.</summary>
    private bool IsWriteCommunity(SnmpRequestContext context)
        => _writeCommunity is not null
        && context.SecurityModel is 1 or 2
        && string.Equals(context.SecurityName, _writeCommunity, StringComparison.Ordinal);

    /// <summary>Whether a USM request's principal is one of this agent's write users.</summary>
    private bool IsWriteUser(SnmpRequestContext context)
        => context.SecurityModel == 3 && _writeUsers.Contains(context.SecurityName);

    /// <summary>
    /// <b>What this requester may write</b> — the write half of <see cref="InView"/>. A write view granted
    /// above (VACM) decides when there is one; otherwise the agent's own words do: the write community, or a
    /// write user. Being vetted by the engine is not among them: it says a user may be answered, as a read
    /// community does, and every user once wrote because of it (H1, at v3). <see langword="null"/> is no
    /// write view at all, and is refused whole.
    /// <see cref="SnmpRequestContext.PrincipalVetted"/> is deliberately absent: it says a principal may be
    /// answered, which the configuration's read <c>Community</c> also sets, and reading is not writing (H1).
    /// </summary>
    internal Func<Oid, bool>? WritableFor(SnmpRequestContext context)
        => context.WriteView
        ?? (IsWriteUser(context) || IsWriteCommunity(context) ? static _ => true : null);

    /// <summary>
    /// <b>The answer said in a vocabulary the requester has</b> — the counterpart of <see cref="InView"/>, at
    /// the other end of the verb.
    /// </summary>
    /// <remarks>
    /// <para>
    /// RFC 1157 has six error statuses and no exception values. The responder reasons in RFC 3416's nineteen
    /// and three, because that is the protocol it implements; folding on the way out is what keeps a v1 peer
    /// from receiving words it has no definition for. Doing it here — once, at the boundary — is why no verb
    /// carries a version: <see cref="InView"/> narrows what the requester can see going in, this narrows what
    /// it is told coming out, and the middle is version-free.
    /// </para>
    /// <para>
    /// A v2 exception value has no v1 spelling at all, so the whole response becomes <c>noSuchName(2)</c>
    /// naming the offending binding, with the request's own varbinds echoed — RFC 3584 §4.1.2.3, and the
    /// behaviour RFC 1157 §4.1.3 describes for a variable that cannot be returned. Every other error comes
    /// back with the request's varbinds too: RFC 1157 knows one shape of error response, the request "of
    /// identical form", and <c>tooBig</c>, which RFC 3416 sends with no bindings at all, is no exception to it.
    /// </para>
    /// </remarks>
    /// <param name="answer">The responder's answer, in v2 vocabulary.</param>
    /// <param name="version">The requester's version.</param>
    /// <param name="asked">The request, whose varbinds a v1 error response echoes.</param>
    private static Pdu ForVersion(Pdu answer, SnmpVersion version, Pdu asked)
    {
        if (version != SnmpVersion.V1) return answer;

        // A refusal no single binding caused (authorizationError, index 0) has no v1 spelling: RFC 1157 §4.1.5
        // answers a SET the community may not make with noSuchName naming the binding, so it names the first.
        if (answer.Status == SnmpErrorStatus.AuthorizationError && answer.ErrorIndex == 0 && answer.Varbinds.Count > 0)
            return answer with { Status = SnmpErrorStatus.NoSuchName, ErrorIndex = 1 };

        int offending = -1;
        for (int i = 0; i < answer.Varbinds.Count && offending < 0; i++)
            if (answer.Varbinds[i].Value.Type is SmiType.EndOfMibView or SmiType.NoSuchObject or SmiType.NoSuchInstance)
                offending = i;

        if (offending >= 0)
            return answer with
            {
                Status = SnmpErrorStatus.NoSuchName,
                ErrorIndex = offending + 1,
                Varbinds = asked.Varbinds,
            };

        // RFC 1157 §4.1.2, §4.1.3 and §4.1.5: every error is answered with "the GetResponse-PDU of identical
        // form" to the request, its error fields aside -- tooBig included, which RFC 3416 answers with no bindings.
        return answer.Status == SnmpErrorStatus.NoError
            ? answer
            : answer with { Status = answer.Status.ToVersion1(), Varbinds = asked.Varbinds };
    }

    /// <summary>
    /// <b>What this requester may see</b> — the conjunction of the access-control view it arrived with, the
    /// MIB's own <c>MAX-ACCESS</c>, and what its protocol version can represent.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Composing the three into the one predicate the traversal already consults is what makes GET, GETNEXT,
    /// GETBULK and walk inherit all three with no new branch — and RFC 3415 §3.2's rule that a traversal
    /// <em>steps over</em> an invisible object rather than stopping at it then applies to all three reasons
    /// for invisibility, not just to VACM.
    /// </para>
    /// <list type="bullet">
    /// <item><b>VACM</b> — whatever an access-control decorator resolved, or everything when there is none.</item>
    /// <item><b>Accessible</b> — RFC 2578 §7.3: a <c>not-accessible</c> object (an INDEX column, typically)
    /// is not readable. It was readable here, so a walk handed out index columns as if they were data. The
    /// <c>IsObjectType</c> guard is load-bearing: <see cref="SnmpMib.Find(Oid)"/> resolves to the nearest
    /// node <em>above</em> an unknown OID, and a structural branch reports <c>NotAccessible</c> by default —
    /// without it, every unregistered OID in the tree would be hidden rather than reported absent.</item>
    /// <item><b>Representable</b> — RFC 3584 §4.2.2.1: a <c>Counter64</c> instance is invisible to a v1
    /// requester, because v1 has no tag for it. Skipping is what the coexistence RFC requires; emitting the
    /// v2 tag to a v1 peer is what the codec was doing.</item>
    /// </list>
    /// </remarks>
    /// <param name="version">The requester's protocol version.</param>
    /// <param name="vacm">The access-control view the request arrived with, or <see langword="null"/> for all.</param>
    /// <param name="snapshot">The values serving this request.</param>
    private Func<Oid, bool> InView(SnmpVersion version, Func<Oid, bool>? vacm, SnmpTwin.Revision snapshot) => oid =>
        (vacm?.Invoke(oid) ?? true)
        && _twin.Mib.Find(oid) is not { IsObjectType: true, Access: SmiAccess.NotAccessible or SmiAccess.AccessibleForNotify }
        && (version != SnmpVersion.V1 || !IsCounter64(oid, snapshot));

    /// <summary>Whether the instance held at <paramref name="oid"/> is a Counter64 — invisible to v1 (RFC 3584 §4.2.2.1).</summary>
    private static bool IsCounter64(Oid oid, SnmpTwin.Revision snapshot)
        => snapshot.TryGet(oid, out SnmpVariableSample? held) && held.Value.Type == SmiType.Counter64;

    private Pdu Get(Pdu request, SnmpVersion version, SnmpRequestContext context, SnmpTwin.Revision snapshot)
    {
        var answers = new SnmpAnswerBuilder(context.MaxResponseSize);

        for (int i = 0; i < request.Varbinds.Count; i++)
        {
            Oid asked = request.Varbinds[i].Oid;

            if (Visible(asked, context) && snapshot.TryGet(asked, out SnmpVariableSample? held))
            {
                // The first binding that does not fit settles the answer (`tooBig`, nothing after it can
                // change that), so the rest of the request is not resolved for a reply that will not carry it.
                if (!answers.TryAdd(new Varbind(asked, held.Value))) return TooBig(request);
                continue;
            }

            // v1 has no exception values (RFC 3416 §4.2.1), so the whole request fails at this index.
            if (version == SnmpVersion.V1)
                return request with { Status = SnmpErrorStatus.NoSuchName, ErrorIndex = i + 1, Varbinds = request.Varbinds };

            // The shared catalog describes many objects this responder does not implement.
            // Only a visible instance under the same object establishes support (RFC 3416 §4.2.1).
            if (!answers.TryAdd(new Varbind(asked, SnmpValue.Exception(
                Visible(asked, context) && _twin.Mib.Find(asked) is { IsObjectType: true } node
                    && snapshot.Successor(node.Oid, context.ReadView) is { } instance && instance.Object.Oid.StartsWith(node.Oid)
                    ? SmiType.NoSuchInstance
                    : SmiType.NoSuchObject))))
                return TooBig(request);
        }

        // GET answers all or nothing: RFC 3416 §4.2.1 says a response too large to send is `tooBig` with an
        // empty varbind list, not a truncated one -- the manager asked for specific objects and a short
        // answer would silently look like the rest do not exist.
        return answers.Overflowed
            ? TooBig(request)
            : request with { ErrorStatus = 0, ErrorIndex = 0, Varbinds = [.. answers.ToVarbinds()] };
    }

    private static Pdu Next(Pdu request, SnmpRequestContext context, SnmpTwin.Revision snapshot)
    {
        var answers = new SnmpAnswerBuilder(context.MaxResponseSize);

        // GETNEXT answers every varbind, so exhaustion is reported in the slot the caller asked about --
        // RFC 3416 §4.2.2: the response has one varbind per request varbind, marked endOfMibView.
        // The first one that does not fit ends the work: each successor is a search of the twin through the
        // requester's view, and none of them can turn a `tooBig` back into an answer.
        foreach (Varbind asked in request.Varbinds)
            if (!answers.TryAdd(snapshot.Successor(asked.Oid, context.ReadView) is { } next ? new Varbind(next.Object.Oid, next.Value) : EndOfMibView(asked.Oid)))
                return TooBig(request);

        // Like GET, and for the same reason: one varbind per request varbind or none at all.
        return answers.Overflowed
            ? TooBig(request)
            : request with { ErrorStatus = 0, ErrorIndex = 0, Varbinds = [.. answers.ToVarbinds()] };
    }

    /// <summary>
    /// GETBULK (RFC 3416 §4.2.3): the first <c>non-repeaters</c> varbinds get one successor each, and the
    /// rest are walked <c>max-repetitions</c> times. The slots that carry those two numbers are the
    /// error-status and error-index fields, which is the protocol's own reuse rather than ours.
    /// </summary>
    /// <remarks>
    /// The layout is the twin's (<see cref="SnmpTwin.Successors"/>): positional, a finished repeater holding
    /// its place with <c>endOfMibView</c>, ended by the first repetition with nothing left in it. What the
    /// agent adds is the requester: its view, and its budget — and the budget is a stopping condition, not an
    /// error, because a GETBULK response may carry fewer bindings than were asked for, where a short GET would
    /// misreport the objects the manager named. The first binding that does not fit ends the response,
    /// non-repeater or repeater alike, so bindings are only ever missing from its end.
    /// </remarks>
    private Pdu Bulk(Pdu request, SnmpRequestContext context, SnmpTwin.Revision snapshot)
    {
        // With a capped request, stop at the first omitted binding. A second repetition of just
        // the accepted columns would change their positions in the response.
        int count = Math.Min(request.Varbinds.Count, MaxVarbindsPerRequest);
        int nonRepeaters = Math.Clamp(request.ErrorStatus, 0, count);
        int repetitions = Math.Clamp(request.ErrorIndex, 0, count < request.Varbinds.Count ? 1 : int.MaxValue);
        Oid[] asked = [.. request.Varbinds.Take(count).Select(binding => binding.Oid)];
        var answers = new SnmpAnswerBuilder(context.MaxResponseSize);
        foreach (SnmpVariableSample next in _twin.Successors(snapshot, asked, nonRepeaters, repetitions, context.ReadView))
            if (!answers.TryAdd(new Varbind(next.Object.Oid, next.Value)))
                break;

        return request with { ErrorStatus = 0, ErrorIndex = 0, Varbinds = [.. answers.ToVarbinds()] };
    }


    /// <summary>The marker GETNEXT mints when the walk has no successor to report (RFC 3416 §4.2.2).</summary>
    private static Varbind EndOfMibView(Oid after) => new(after, SnmpValue.Exception(SmiType.EndOfMibView));

    /// <summary>
    /// The alternate response RFC 3416 §4.2.1, §4.2.2 and §4.2.5 give a GET, a GETNEXT and a SET whose answer
    /// would be larger than the requester can receive: <c>tooBig</c>, index 0, and no bindings. (A v1 requester
    /// is sent its own bindings back instead; see <see cref="ForVersion"/>.)
    /// </summary>
    private static Pdu TooBig(Pdu request)
        => request with { Status = SnmpErrorStatus.TooBig, ErrorIndex = 0, Varbinds = [] };

    private static bool Visible(Oid oid, SnmpRequestContext context) => context.ReadView?.Invoke(oid) ?? true;

    /// <summary>
    /// A write, judged whole before any of it is applied (RFC 3416 §4.2.5): an object the agent does not hold
    /// or that the MIB says cannot be written is <c>notWritable</c>, a value of another type than the object
    /// carries is <c>wrongType</c>, and either refuses the whole PDU with the index of the offending varbind,
    /// so a SET is all or nothing.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Rows are made and unmade by their <c>RowStatus</c></b> (RFC 2579 §2), never as a side effect of a
    /// SET: an instance the agent does not hold may be written only when it is a read-create column of a table
    /// with a status column, and the same PDU's status binding then decides — <c>createAndGo</c> makes the row
    /// <c>active</c> when ready. An incomplete target row stays <c>notReady</c> on <c>createAndWait</c>.
    /// A <c>destroy</c> removes every instance of the row.
    /// Creating what exists, or activating what does not, is <c>inconsistentValue</c>; a column of a row that
    /// does not exist, with nothing to create it, is <c>inconsistentName</c>; <c>notReady</c> is never a
    /// manager's to write (<c>wrongValue</c>). A <c>StorageType</c> of <c>permanent</c> keeps a row from being
    /// destroyed and <c>readOnly</c> from being written at all; a <c>TestAndIncr</c> is written only with the
    /// value it holds, and then holds one more — the advisory lock RFC 2579 describes.
    /// </para>
    /// <para>
    /// The MIB's MAX-ACCESS judges only what a MIB describes as an object type — the same
    /// <c>IsObjectType</c> guard <see cref="InView"/> reads by, and for the same reason: for an object no
    /// MIB names, <see cref="SnmpMib.Find(Oid)"/> answers the nearest branch above it, whose access is not a
    /// statement about the object. An agent serving a capture or standing in front of a device holds such
    /// objects, and they stay writable, held only to the type they carry.
    /// </para>
    /// </remarks>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "The in-memory Change owns no resources. Only a staged SET transfers lifetime to the coordinator.")]
    private Pdu Set(Pdu request, SnmpRequestContext context, CancellationToken cancellationToken)
    {
        // Access first, before anything about the objects is disclosed: a principal with no write view learns
        // nothing about which objects exist or are writable (RFC 3413 §3.2(5) precedes §4.2.5's phase 1).
        if (WritableFor(context) is not { } writable)
            return request with { Status = SnmpErrorStatus.AuthorizationError, ErrorIndex = 0 };

        // Then whether it can be answered at all, which needs nothing judged: the response to a SET is its
        // own bindings back (RFC 3416 §4.2.5), so its size is the request's. One that would not fit ends
        // here, as tooBig -- found after the commit, the write would stand and the manager never hear of it.
        var echoed = new SnmpAnswerBuilder(context.MaxResponseSize);
        foreach (Varbind write in request.Varbinds) echoed.TryAdd(write);
        if (echoed.Overflowed) return TooBig(request);

        // A SET of the requester's own usmUserTable keys (RFC 3414 §5) is the engine's to apply, and this
        // responder's to allow: "access to this column can be public" is the operator's choice of write view,
        // which is asked here like any other instance's. The engine used to apply it before any layer was asked.
        if (context.UsmKeyChange is { } changeKeys && request.Varbinds.Any(static write => write.Oid.StartsWith(UsmKeyChange.UserEntry)))
        {
            for (int i = 0; i < request.Varbinds.Count; i++)
                if (!writable(request.Varbinds[i].Oid))
                    return request with { Status = SnmpErrorStatus.NoAccess, ErrorIndex = i + 1 };
            // An engine-side key change cannot participate in an AgentX twin transaction.
            return context.PrepareSet is null ? changeKeys(request) : request with { Status = SnmpErrorStatus.ResourceUnavailable, ErrorIndex = 1 };
        }

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SnmpTwin.Revision snapshot = _twin.Current;
            var change = new SnmpTwin.Change(_twin, snapshot);
            Pdu answer = Prepare(request, writable, snapshot, change);
            if (answer.Status != SnmpErrorStatus.NoError) return answer;
            cancellationToken.ThrowIfCancellationRequested();
            if (context.PrepareSet is { } stage)
            {
                stage(change);
                return answer;
            }

            // A concurrent poll or SET changed what this one was judged by. Recheck the serial, constraints and row.
            if (change.Commit()) return answer;
        }
    }

    private Pdu Prepare(Pdu request, Func<Oid, bool> writable, SnmpTwin.Revision snapshot, SnmpTwin.Change change)
    {
        Dictionary<Oid, SnmpRowWrite> rows = [];
        var rowOf = new SnmpRowWrite?[request.Varbinds.Count];
        var held = new SnmpVariableSample?[request.Varbinds.Count];
        for (int i = 0; i < request.Varbinds.Count; i++)
        {
            Varbind write = request.Varbinds[i];
            if (!writable(write.Oid))
                return request with { Status = SnmpErrorStatus.NoAccess, ErrorIndex = i + 1 };   // outside the write view
            MibNode? definition = _twin.Mib.Find(write.Oid);
            if (definition is { IsObjectType: false }) definition = null;
            SnmpRowWrite? row = definition is { Kind: MibNodeKind.Column } && write.Oid.Length > definition.Oid.Length
                ? RowOf(rows, definition, write.Oid)
                : null;

            if (definition is { Access: SmiAccess.ReadCreate or SmiAccess.ReadWrite })
            {
                if (definition.Syntax is { } declared && declared != write.Value.Type)
                    return request with { Status = SnmpErrorStatus.WrongType, ErrorIndex = i + 1 };
                if (definition.Validate(write.Value) is { } violation && violation != SnmpErrorStatus.NoError)
                    return request with { Status = violation, ErrorIndex = i + 1 };
            }
            if (change.TryGet(write.Oid, out SnmpVariableSample? current))
            {
                if (definition is { Access: not (SmiAccess.ReadWrite or SmiAccess.ReadCreate) })
                    return request with { Status = SnmpErrorStatus.NotWritable, ErrorIndex = i + 1 };   // the MIB says so
                if (write.Value.Type != current.Value.Type)
                    return request with { Status = SnmpErrorStatus.WrongType, ErrorIndex = i + 1 };
            }
            else if (row is null || definition is not { Access: SmiAccess.ReadCreate })
            {
                return request with { Status = SnmpErrorStatus.NotWritable, ErrorIndex = i + 1 };
            }

            if (write.Value.Type is SmiType.Null or SmiType.NoSuchObject or SmiType.NoSuchInstance or SmiType.EndOfMibView)
                return request with { Status = SnmpErrorStatus.WrongType, ErrorIndex = i + 1 };

            // A TestAndIncr is a lock: the SET names the value the manager last read, and any other is stale.
            if (definition?.SyntaxName == TestAndIncrConvention && current is not null && write.Value != current.Value)
                return request with { Status = SnmpErrorStatus.InconsistentValue, ErrorIndex = i + 1 };

            row?.Add(i, write, definition!);
            (rowOf[i], held[i]) = (row, current);
        }

        foreach (SnmpRowWrite row in rows.Values)
            if (row.Judge(change, request.Varbinds) is var (status, refused))
                return request with { Status = status, ErrorIndex = refused + 1 };

        DateTimeOffset at = TimeProvider.System.GetUtcNow();
        // Stage the table time with the row so rollback restores both. Respect an explicitly served sysUpTime.
        // The time a table last changed never goes back, so a later row change conflicts. sysUpTime moving on does not.
        foreach (SnmpRowWrite row in rows.Values)
        {
            if (TargetRows.GetValueOrDefault(row.Entry)?.Changed is not { } stamp || !change.TryGet(stamp, out _)
                || (row.Destroys && !snapshot.TryGet(row.Status.Oid.Concat(row.Index), out _))) continue;
            SnmpValue uptime = snapshot.TryGet(SnmpNotificationPreamble.SysUpTime0, out SnmpVariableSample? sample) && sample.Value.Type == SmiType.TimeTicks
                ? sample.Value : SnmpValue.TimeTicks(_twin.UptimeTicks);
            change.Put(stamp, new SnmpVariableSample(stamp, uptime, at) { Target = _twin.Target.Name });
        }
        foreach (SnmpRowWrite row in rows.Values.Where(row => row.BecameReady))
        {
            Oid status = row.Status.Oid.Concat(row.Index);
            change.Put(status, new SnmpVariableSample(status, SnmpValue.Integer(NotInService), at) { Target = _twin.Target.Name });
        }
        foreach (SnmpRowWrite row in rows.Values.Where(row => row.Destroys))
            foreach (Oid instance in row.Instances(_twin.Mib)) change.Put(instance, null);

        for (int i = 0; i < request.Varbinds.Count; i++)
        {
            Varbind write = request.Varbinds[i];
            if (rowOf[i] is { Destroys: true }) continue;                         // destroyed, or never made: nothing of it is kept
            SnmpValue value = rowOf[i] is { } row && row.IsStatus(i) ? row.Committed
                : held[i] is { } current && _twin.Mib.Find(write.Oid) is { IsObjectType: true, SyntaxName: TestAndIncrConvention } ? Incremented(current.Value)
                : write.Value;
            change.Put(write.Oid, new SnmpVariableSample(write.Oid, value, at) { Target = _twin.Target.Name });
        }

        return request with { ErrorStatus = 0, ErrorIndex = 0 };
    }
}
