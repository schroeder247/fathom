// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Buffers;
using System.Net;
using System.Runtime.CompilerServices;
using Fathom.Asn;
using Fathom.Snmp;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Fathom;

/// <summary>
/// <b>The wire as a node.</b> Encodes a request, hands it to an exchange, and yields each varbind of the
/// reply as a sample — so the stream the tree above it advertises is a stream all the way down.
/// </summary>
/// <remarks>
/// <para>
/// The channel owns <i>protocol</i> decisions and nothing else: which PDU a verb becomes, how a walk knows it
/// has left its subtree, and that an error status is the agent's answer rather than a transport failure.
/// Correlation, retransmission, bounds and sockets are the exchange's, below it; policy, precedence and
/// scheduling are the tree's, above it.
/// </para>
/// <para>
/// A walk is a loop and cannot be otherwise: each request depends on the last reply, so the round trips are
/// inherently serial. GETBULK (RFC 3416 §4.2.3) makes each of them a batch of successors on v2c; v1 has only
/// GETNEXT. That is the protocol, not a limitation of the shape — and it is exactly why yielding matters,
/// since a caller can act on row one while the next batch is still in flight.
/// </para>
/// </remarks>
public sealed class SnmpChannel : ISnmpChannel, IFathomCircuit
{
    private readonly ISnmpExchange _exchange;

    /// <inheritdoc/>
    public FathomCircuit Circuit => (_exchange as IFathomCircuit)?.Circuit ?? FathomCircuit.None;
    private readonly ISnmpCodec _codec;
    private readonly IRequestIdSource _ids;
    private readonly ILogger _logger;
    private readonly TimeProvider _clock;
    private readonly SnmpClientTelemetry _telemetry;
    private Task? _discovering;

    /// <summary>Create a channel.</summary>
    /// <param name="target">Whose values it carries.</param>
    /// <param name="exchange">The request/reply substrate beneath it.</param>
    /// <param name="codec">How a message becomes bytes.</param>
    /// <param name="ids">Where request ids come from; random by default.</param>
    /// <param name="logger">Where the wire is logged — PDUs out and in, varbinds at Trace; silent when <see langword="null"/>.</param>
    /// <param name="clock">The clock samples are stamped by; the system clock by default.</param>
    /// <param name="metrics">Where each operation is measured; the package's own meter when <see langword="null"/>.</param>
    public SnmpChannel(SnmpTarget target, ISnmpExchange exchange, ISnmpCodec codec, IRequestIdSource? ids = null, ILogger? logger = null, TimeProvider? clock = null, FathomMetrics? metrics = null)
    {
        _logger = logger ?? NullLogger.Instance;
        _clock = clock ?? TimeProvider.System;
        Target = target ?? throw new ArgumentNullException(nameof(target));
        _exchange = exchange ?? throw new ArgumentNullException(nameof(exchange));
        _codec = codec ?? throw new ArgumentNullException(nameof(codec));
        _ids = ids ?? RandomRequestIds.Shared;
        _telemetry = new SnmpClientTelemetry(target, exchange, metrics, _clock);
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

    // As many PDUs as it takes to fit, read as one GET; a tooBig is asked again for less, and remembered.
    private IAsyncEnumerable<SnmpVariableSample> FittedAsync(IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken)
        => SnmpRequestBudget.GetAsync(
            Asking(objects),
            _ => ValueTask.FromResult(SnmpRequestBudget.Unfragmented - Envelope()),
            (part, ct) => OnceAsync(PduType.GetRequest, part, ct),
            refused => _logger.OperationSplit(PduType.GetRequest, Target.ResolvedEndPoint, refused, 0),
            cancellationToken);

    /// <summary>
    /// What a v1/v2c GET costs before its first binding: version, community, PDU header — encoded rather than
    /// estimated, with the request id at its widest — plus the two bytes each of the three enclosing lengths
    /// (the binding list, the PDU, the message) can grow by once their contents pass 127 bytes.
    /// </summary>
    private int Envelope()
    {
        var empty = new ArrayBufferWriter<byte>();
        _codec.Encode(
            new SnmpMessage
            {
                Version = Target.Version,
                Community = Target.Community.Reveal(),
                Pdu = new Pdu { Type = PduType.GetRequest, RequestId = int.MaxValue, Varbinds = [] },
            },
            empty);
        return empty.WrittenCount + 3 * 2;
    }

    /// <inheritdoc/>
    public IAsyncEnumerable<SnmpVariableSample> SetAsync(
        IReadOnlyList<Varbind> values, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(values);
        // One PDU, always: RFC 3416 §4.2.5 makes a SET one transaction, and two PDUs would be two.
        return _telemetry.Operation(FathomTelemetryNames.SpanSet, OnceAsync(PduType.SetRequest, Writing(values), cancellationToken));
    }

    /// <inheritdoc/>
    public IAsyncEnumerable<SnmpVariableSample> GetNextAsync(
        IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(objects);
        return _telemetry.Operation(FathomTelemetryNames.SpanGetNext, OnceAsync(PduType.GetNextRequest, Asking(objects), cancellationToken));
    }

    /// <inheritdoc/>
    public IAsyncEnumerable<SnmpVariableSample> GetBulkAsync(
        IReadOnlyList<SnmpObjectReference> objects, int nonRepeaters, int maxRepetitions, CancellationToken cancellationToken = default)
    {
        RequireBulk(objects, nonRepeaters, maxRepetitions);
        if (Target.Version == SnmpVersion.V1) throw NoBulkAtV1(Target);
        return _telemetry.Operation(FathomTelemetryNames.SpanGetBulk, OnceAsync(
            PduType.GetBulkRequest, Asking(objects), cancellationToken,
            maxRepetitions: maxRepetitions, nonRepeaters: nonRepeaters));
    }

    /// <summary>
    /// The read form of what a caller asked for: one binding an object, carrying NULL (RFC 3416 §4.2.1) — and
    /// the one place a reference becomes a name on the wire, so the one place a reference that names nothing
    /// is refused.
    /// </summary>
    /// <param name="objects">The objects to ask for.</param>
    /// <exception cref="SnmpUnknownObjectException">A reference has no OID, or an OID of one arc.</exception>
    internal static Varbind[] Asking(IReadOnlyList<SnmpObjectReference> objects)
    {
        var bindings = new Varbind[objects.Count];
        for (int i = 0; i < bindings.Length; i++) bindings[i] = new Varbind(Named(objects[i]), SnmpValue.Null);
        return bindings;
    }

    /// <summary>The bindings of a SET, each naming an object that can be named on the wire.</summary>
    /// <param name="values">The bindings to write.</param>
    /// <exception cref="SnmpUnknownObjectException">A binding's OID has fewer than two arcs.</exception>
    internal static IReadOnlyList<Varbind> Writing(IReadOnlyList<Varbind> values)
    {
        foreach (Varbind value in values) Named(new SnmpObjectReference(value.Oid));
        return values;
    }

    /// <summary>
    /// A reference's OID, when it is one an agent can be asked for. X.690 §8.19.4 packs an OID's first two arcs
    /// into its first octet, so an OID of one arc has no encoding and names no object; and a name no MIB resolved
    /// has no OID at all. Refused here, where the caller wrote it, in the words of what was asked — never left
    /// for the encoder to refuse as a BER error about a question nobody recognises.
    /// </summary>
    /// <param name="reference">What the caller asked for.</param>
    internal static Oid Named(SnmpObjectReference reference) => reference.Oid.Length switch
    {
        >= 2 => reference.Oid,
        0 => throw new SnmpUnknownObjectException(reference.Name),
        _ => throw new SnmpUnknownObjectException(
            reference.Name,
            $"'{reference.Name}' names no object an agent can be asked for: an OID needs at least two arcs (X.690 §8.19.4)"),
    };

    /// <summary>The counts a GETBULK PDU can carry: neither negative (RFC 3416 §4.2.3 makes both non-negative INTEGERs).</summary>
    internal static void RequireBulk(IReadOnlyList<SnmpObjectReference> objects, int nonRepeaters, int maxRepetitions)
    {
        ArgumentNullException.ThrowIfNull(objects);
        ArgumentOutOfRangeException.ThrowIfNegative(nonRepeaters);
        ArgumentOutOfRangeException.ThrowIfNegative(maxRepetitions);
    }

    /// <summary>Why a v1 channel will not send a GETBULK: RFC 1157 has no such PDU, and a v1 agent refuses one.</summary>
    internal static NotSupportedException NoBulkAtV1(SnmpTarget target)
        => new($"'{target.Name}' speaks SNMPv1, which has no GETBULK (RFC 1157); use GETNEXT, or v2c or v3");

    /// <summary>
    /// How many successors one GETBULK of a walk asks for by default (RFC 3416 §4.2.3), the default of
    /// <see cref="SnmpTarget.MaxRepetitions"/>. A table of a thousand rows is forty round trips at this, not a
    /// thousand; the reply still fits a datagram, and an agent trims what it cannot.
    /// </summary>
    public const int BulkRepetitions = 25;

    /// <inheritdoc/>
    /// <remarks>
    /// <para>
    /// v2c walks with GETBULK, every step a batch of successors; v1 has only GETNEXT (RFC 1157) and walks one
    /// object at a time.
    /// </para>
    /// <para>
    /// <b>Four ways a walk ends</b>, and every one of them is the agent telling us so. Two are read off a
    /// binding: an exception value, an OID outside the subtree. The third is
    /// read off the <i>round trip</i> -- a reply that advanced the cursor by nothing, which includes the
    /// empty variable-binding list RFC 3416 §4.2.3 explicitly permits. Testing only the bindings
    /// meant an empty reply tested none of them and the loop re-sent the same request for ever, at
    /// full speed, which is a flood the manager aims at its own device (<c>HostilePeerTests</c>).
    /// </para>
    /// <para>
    /// The fourth belongs to v1 alone: RFC 1157 §4.1.3 has an agent answer a GETNEXT with no successor by
    /// refusing it, <c>noSuchName(2)</c>. That is the conformant end of every v1 walk, so it ends the
    /// enumeration rather than escaping as an error -- while any other error status, and the same status at
    /// v2c (which ends a walk with <c>endOfMibView</c> instead), still raises.
    /// </para>
    /// <para>
    /// <b>And one way it is cut short</b>: an OID that did not increase. RFC 3416 §4.2.2 answers each binding
    /// with its lexicographic successor, so an agent that answers the same OID again, or an earlier one, has
    /// stopped walking and started looping. The walk stops there -- the peer is not assumed honest, and asking
    /// again would never end -- but it stops as an <see cref="SnmpProtocolException"/> after the rows already
    /// yielded, as a timeout part-way through does: what was read is the caller's, and what lies beyond was
    /// never read. Ended quietly instead, a table with its tail missing read as the whole table. A step answered with
    /// no bindings at all is cut short the same way: RFC 3416 §4.2.3 allows it, and it is not the end of the view.
    /// </para>
    /// <para>
    /// <b>A walk rooted at an instance answers the instance</b>, as <c>snmpwalk sysName.0</c> does: a subtree
    /// that holds nothing beneath its root is asked for the root itself with one GET, and yields it when the
    /// device has it. Nothing at all was the wrong answer for an object the device plainly holds.
    /// </para>
    /// </remarks>
    public IAsyncEnumerable<SnmpVariableSample> WalkAsync(
        SnmpObjectReference root, CancellationToken cancellationToken = default)
    {
        Named(root);
        var beyond = new StrongBox<bool>();
        return _telemetry.Operation(FathomTelemetryNames.SpanWalk, OrInstanceAsync(SubtreeAsync(root, beyond, cancellationToken), root, beyond, FittedAsync, Target, cancellationToken));
    }

    /// <summary>
    /// A walk, or — when it yielded nothing — the root itself, read with one GET (Net-SNMP's <c>snmpwalk</c>
    /// fallback). An exception value, or v1's <c>noSuchName</c>, means the device does not hold it either, and
    /// the walk stays empty. Only a walk the agent ended by pointing <i>past</i> the subtree (<paramref name="beyond"/>)
    /// falls back: an empty or stalled reply is a peer with nothing sane to say, and asking it again is the
    /// flood <c>HostilePeerTests</c> forbids.
    /// </summary>
    internal static async IAsyncEnumerable<SnmpVariableSample> OrInstanceAsync(
        IAsyncEnumerable<SnmpVariableSample> walk,
        SnmpObjectReference root,
        StrongBox<bool> beyond,
        Func<IReadOnlyList<SnmpObjectReference>, CancellationToken, IAsyncEnumerable<SnmpVariableSample>> get,
        SnmpTarget target,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        bool any = false;
        await foreach (SnmpVariableSample sample in walk.ConfigureAwait(false))
        {
            any = true;
            yield return sample;
        }

        if (any || !beyond.Value || root.Oid.Count < 2) yield break;

        List<SnmpVariableSample> instance = [];
        try
        {
            instance = await get([root], cancellationToken).Where(sample => !sample.Value.IsException).ToListAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (SnmpErrorException refused) when (target.Version == SnmpVersion.V1 && refused.ErrorStatus == SnmpErrorStatus.NoSuchName)
        {
            // RFC 1157 §4.1.2: v1 says "no such object" by refusing the GET; the walk is simply empty.
        }

        foreach (SnmpVariableSample sample in instance) yield return sample;
    }

    private async IAsyncEnumerable<SnmpVariableSample> SubtreeAsync(
        SnmpObjectReference root, StrongBox<bool> beyond, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        Oid subtree = root.Oid;
        Oid cursor = subtree;
        PduType step = Target.Version == SnmpVersion.V1 ? PduType.GetNextRequest : PduType.GetBulkRequest;

        // How many rows a GETBULK step asks for. Starts at the ceiling and, when the agent calls a step too
        // big (RFC 3416 §4.2.1), halves -- and STAYS halved for the rest of the walk. Halving only the one
        // step meant every following step asked for 25 again and paid a tooBig round trip before asking for
        // less: a walk of a large table against a small-message agent was two datagrams per step for its
        // whole length. What the agent refused once it will refuse again; the walk remembers.
        int repetitions = Target.MaxRepetitions;

        // How many objects the walk has read. The agent decides where a walk ends; this decides how far the
        // manager follows one that never does (Target.MaxWalkRows).
        int read = 0;

        while (true)
        {
            Oid began = cursor;
            bool ended = false;
            bool refusedAsTooBig = false;

            IAsyncEnumerator<SnmpVariableSample> round = OnceAsync(
                step, [new Varbind(cursor, SnmpValue.Null)], cancellationToken, maxRepetitions: repetitions)
                .GetAsyncEnumerator(cancellationToken);
            try
            {
                while (true)
                {
                    SnmpVariableSample sample;

                    // The catch cannot wrap a `yield return` (C# forbids it), which is why the step and the
                    // yield are separated rather than written as an `await foreach`.
                    try
                    {
                        if (!await round.MoveNextAsync().ConfigureAwait(false)) break;
                        sample = round.Current;
                    }
                    catch (SnmpErrorException refused) when (EndsAWalk(refused))
                    {
                        ended = beyond.Value = true;
                        break;
                    }
                    catch (SnmpErrorException refused) when (step == PduType.GetBulkRequest && refused.ErrorStatus == SnmpErrorStatus.TooBig && repetitions > 1)
                    {
                        refusedAsTooBig = true;
                        break;
                    }

                    Oid found = sample.Object.Oid;
                    if (sample.Value.IsException) { ended = beyond.Value = true; break; }
                    if (!found.StartsWith(subtree)) { ended = beyond.Value = true; break; }
                    if (found.CompareTo(cursor) <= 0) throw NotIncreasing(Target.ResolvedEndPoint, cursor, found);
                    if (++read > Target.MaxWalkRows) throw OverBudget(Target.ResolvedEndPoint, subtree, Target.MaxWalkRows);

                    cursor = found;
                    yield return sample;
                }
            }
            finally
            {
                await round.DisposeAsync().ConfigureAwait(false);
            }

            if (refusedAsTooBig)
            {
                _logger.OperationSplit(step, Target.ResolvedEndPoint, 1, repetitions);
                repetitions /= 2;
                continue;                                   // the same cursor, fewer rows, and remembered
            }

            if (ended) yield break;

            // A round trip that moved the cursor nowhere answered no binding at all. RFC 3416 §4.2.3 lets a
            // responder trim a GETBULK that far, so it is not the end of the view; asking again sends the identical
            // request and gets the identical answer, so the walk stops -- as cut short, never as complete.
            if (cursor.Equals(began)) throw NoBindings(Target.ResolvedEndPoint, cursor);
        }
    }

    // RFC 1157 §4.1.3: a v1 agent with no lexicographic successor refuses the GETNEXT rather than answering
    // it. Only v1, and only that status -- everything else is a real error the caller must see.
    private bool EndsAWalk(SnmpErrorException refused)
        => Target.Version == SnmpVersion.V1 && refused.ErrorStatus == SnmpErrorStatus.NoSuchName;

    /// <summary>What a walk raises when the agent answers an OID that is not past the one before it (RFC 3416 §4.2.2).</summary>
    /// <param name="from">The agent.</param>
    /// <param name="after">The last OID the walk had reached.</param>
    /// <param name="answered">The OID answered next.</param>
    internal static SnmpProtocolException NotIncreasing(IPEndPoint from, Oid after, Oid answered)
        => new($"{from} cut the walk short with an OID not increasing: {answered} after {after}. RFC 3416 §4.2.2 answers with the " +
               "lexicographic successor; the rows before it were read, and whatever lies beyond it was not");

    /// <summary>What a walk raises when it has read as many objects as its target allows one walk (<see cref="SnmpTarget.MaxWalkRows"/>).</summary>
    /// <param name="from">The agent.</param>
    /// <param name="subtree">The subtree walked.</param>
    /// <param name="budget">How many objects the walk was allowed.</param>
    internal static SnmpProtocolException OverBudget(IPEndPoint from, Oid subtree, int budget)
        => new($"The walk of {subtree} on {from} was cut short at {budget} objects, the most one walk of this target reads " +
               "(MaxWalkRows). The agent had not ended the subtree; the rows before the limit were read, and whatever lies " +
               "beyond it was not. Raise MaxWalkRows on the target if the table really is that large");

    /// <summary>
    /// What a walk raises when a step is answered with no bindings at all. RFC 3416 §4.2.3 lets an agent trim a GETBULK
    /// response down to none when not even one binding fits, so an empty answer says nothing of where the view ends;
    /// only <c>endOfMibView</c>, or an OID past the subtree, does (RFC 3413 §3.1). Ended quietly instead, a table with its
    /// tail missing read as the whole table.
    /// </summary>
    /// <param name="from">The agent.</param>
    /// <param name="after">The last OID the walk had reached.</param>
    internal static SnmpProtocolException NoBindings(IPEndPoint from, Oid after)
        => new($"{from} answered the walk with no variable bindings past {after}. An agent trims a response that far when not " +
               "even one binding fits (RFC 3416 §4.2.3), which is not the end of its view; the rows before it were read, and " +
               "whatever lies beyond it was not");

    /// <summary>What a reply is when its bytes are not an SNMP message: the decoder's refusal, in the family every caller filters on.</summary>
    /// <param name="from">The peer that sent it.</param>
    /// <param name="malformed">The decoder's own exception.</param>
    internal static SnmpProtocolException Undecodable(IPEndPoint from, Exception malformed)
        => new($"{from} answered with a datagram that is not an SNMP message: {malformed.Message}", malformed);

    /// <summary>
    /// RFC 3416 §4.2.1: a request is answered with a Response-PDU. Any other PDU carrying the request's id from
    /// the request's address is not an answer — and the one that passes every other check is the request
    /// itself, reflected: it corresponds binding for binding, reports no error, and its values are the NULLs it
    /// was sent with.
    /// </summary>
    /// <param name="answer">The PDU that came back.</param>
    /// <param name="asked">The operation that was sent.</param>
    /// <param name="from">The peer, named in the message.</param>
    internal static void RequireResponse(Pdu answer, PduType asked, IPEndPoint from)
    {
        if (answer.Type != PduType.Response)
            throw new SnmpProtocolException(
                $"{from} answered a {asked} with a {answer.Type} PDU where RFC 3416 §4.2.1 has a {nameof(PduType.Response)}; " +
                "it is not an answer, and reading it as one would report the values the request itself carried");
    }

    /// <summary>
    /// One exchange, streamed. The reply's varbinds become samples as they are read, each stamped with the
    /// target — the first stamp of the journey up, and the reason a merged stream stays attributable.
    /// </summary>
    private async IAsyncEnumerable<SnmpVariableSample> OnceAsync(
        PduType type, IReadOnlyList<Varbind> bindings, [EnumeratorCancellation] CancellationToken cancellationToken, int maxRepetitions = 0, int nonRepeaters = 0)
    {
        // Over TLS or DTLS the agent's context engine is learned before the first request names it (RFC 5343 §3.1).
        if (_codec is TsmCodec { Discovering: true } tsm && !IsDiscoveryProbe(type, bindings))
            await Discovery(tsm).WaitAsync(cancellationToken).ConfigureAwait(false);
        IPEndPoint destination = Target.ResolvedEndPoint;
        SnmpRequestBudget.RequireSendable(bindings, Envelope, destination);
        int requestId;
        int messageId;
        ReadOnlyMemory<byte> reply;
        SnmpMessage response;
        // Pooled, and given back (cleared: it holds the community) once the reply is parsed, not when the caller
        // stops reading the samples: a GET is the path every poll takes, and an ArrayBufferWriter was an array per request.
        using (var buffer = new PooledBufferWriter())
        {
            while (true)
            {
                messageId = requestId = _ids.NextId();
                var message = new SnmpMessage
                {
                    Version = Target.Version,
                    Community = Target.Community.Reveal(),
                    // A GETBULK carries its repetitions where a response carries its error index (RFC 3416 §4.2.3).
                    Pdu = type == PduType.GetBulkRequest
                        ? new Pdu { Type = type, RequestId = requestId, Varbinds = bindings, NonRepeaters = nonRepeaters, MaxRepetitions = maxRepetitions }
                        : new Pdu { Type = type, RequestId = requestId, Varbinds = bindings },
                };
                _codec.Encode(message, buffer);

                _logger.OperationStarted(type, destination, bindings.Count, requestId);
                try
                {
                    using FathomMetrics.ActiveRequest _ = _telemetry.Request();
                    if (_exchange is ResilientSnmpExchange resilient && _codec is TsmCodec secure)
                    {
                        reply = await resilient.ExchangeAsync(buffer.WrittenMemory, requestId, Target.ResolvedEndPoint, Target.Timeout,
                            null, Renew, cancellationToken).ConfigureAwait(false);

                        (ReadOnlyMemory<byte>, int) Renew()
                        {
                            int next = messageId = _ids.NextId();
                            return (secure.Encode(message, next), next);
                        }
                    }
                    else
                    {
                        reply = await _exchange.ExchangeAsync(buffer.WrittenMemory, requestId, Target.ResolvedEndPoint, Target.Timeout, cancellationToken)
                            .ConfigureAwait(false);
                    }
                    break;
                }
                catch (SnmpRequestIdInUseException)
                {
                    // Ids are random draws, and this one is in flight to the same target under another request:
                    // nothing was sent, so the request is written again under a fresh one.
                    buffer.ResetWrittenCount();
                }
                // Where the channel meets the wire: what fails beneath leaves saying which device it was (the filter names it and never catches).
                catch (SnmpException failed) when (failed.Named(Target))
                {
                    throw;
                }
            }

            // Parsed while the request is still held: an exchange may answer with memory of its own request
            // (a peer that reflects it, a double), and the parse materialises what it keeps.
            try
            {
                response = _codec is TsmCodec transport ? transport.ParseResponse(reply, messageId) : _codec.Parse(reply);
                if (response.Pdu.RequestId != requestId || (_codec is not TsmCodec
                    && (response.Version != Target.Version || response.Community != Target.Community.Reveal())))
                    throw new SnmpProtocolException($"{destination} returned a reply for a different request, version or community");
            }
            catch (Exception malformed) when (malformed is BerException or FormatException)
            {
                throw Undecodable(destination, malformed);
            }
        }

        RequireResponse(response.Pdu, type, destination);

        // An error status is the AGENT's answer — it heard the question and refused it — which is a
        // different fact from a timeout and must not arrive as one.
        if (response.Pdu.ErrorStatus != 0)
        {
            _logger.OperationError(type, destination, response.Pdu.Status, response.Pdu.ErrorIndex, requestId);
            throw new SnmpErrorException(response.Pdu.Status, response.Pdu.ErrorIndex, bindings) { Target = Target.Name is { Length: > 0 } name ? name : destination.ToString() };
        }

        // RFC 3416 §4.2.1: a GET/SET response carries one binding per requested binding, in order. Checked
        // because the failure is otherwise silent -- nothing downstream can tell that result[0] is not the
        // object the caller asked for -- and because v1/v2c authenticate nothing, so "the peer" is anyone on
        // the path. The v3 channel has always done this; this is the same rule for the common versions.
        response.Pdu.RequireAnswers(type, bindings, destination);

        _logger.OperationCompleted(type, destination, response.Pdu.Varbinds.Count, requestId);
        DateTimeOffset at = _clock.GetUtcNow();
        foreach (Varbind varbind in response.Pdu.Varbinds)
        {
            if (_logger.IsEnabled(LogLevel.Trace)) _logger.VarbindReceived(destination, varbind.Oid.ToString(), varbind.Value);   // the varbinds, only when asked
            yield return new SnmpVariableSample(varbind.Oid, varbind.Value, at) { Target = Target.Name };
        }
    }

    // RFC 5343 §3.1's probe: the one request an agent takes under localEngineID whatever else it would refuse.
    private static bool IsDiscoveryProbe(PduType type, IReadOnlyList<Varbind> bindings)
        => type is PduType.GetRequest && bindings is [{ } only] && only.Oid == SnmpEngineGroup.EngineId;

    /// <summary>
    /// The context engine discovery a TSM codec still needs, run once however many requests wait on it: an agent that
    /// answers without an <c>snmpEngineID</c> (or refuses it) settles on <c>localEngineID</c>; one that does not answer
    /// leaves it to the next request to try again, as its own request would have failed anyway.
    /// </summary>
    private Task Discovery(TsmCodec tsm)
    {
        if (Volatile.Read(ref _discovering) is { } running) return running;
        var made = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (Interlocked.CompareExchange(ref _discovering, made.Task, null) is { } raced) return raced;
        _ = RunAsync();
        return made.Task;

        async Task RunAsync()
        {
            try
            {
                byte[]? engine = await _telemetry.OperationAsync(FathomTelemetryNames.SpanDiscover, EngineAsync).ConfigureAwait(false);

                tsm.Discovered(engine);
                _logger.ContextEngineDiscovered(Target.ResolvedEndPoint, engine is null ? "localEngineID" : Convert.ToHexString(engine));
                made.SetResult();
            }
#pragma warning disable CA1031 // handed to every request waiting on it, which throws it as its own failure
            catch (Exception failure)
#pragma warning restore CA1031
            {
                Volatile.Write(ref _discovering, null);
                made.SetException(failure);
            }
        }

        async Task<byte[]?> EngineAsync()
        {
            try
            {
                return await SnmpContextEngineDiscovery.EngineIdOfAsync(FittedAsync([SnmpEngineGroup.EngineId], CancellationToken.None)).ConfigureAwait(false);
            }
            catch (SnmpErrorException)
            {
                return null;                                                                          // heard, and declined
            }
        }
    }

    /// <inheritdoc/>
    /// <remarks>The exchange is shared across a target's channels, so a channel never closes it.</remarks>
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>What names a failure for the device it was about.</summary>
internal static class SnmpFailureNaming
{
    /// <summary>Names <paramref name="failure"/> for <paramref name="target"/> unless it is named already, and answers <see langword="false"/>: an exception filter that never catches.</summary>
    internal static bool Named(this SnmpException failure, SnmpTarget target)
    {
        failure.Target ??= target.Name is { Length: > 0 } name ? name : target.ResolvedEndPoint.ToString();
        return false;
    }
}
