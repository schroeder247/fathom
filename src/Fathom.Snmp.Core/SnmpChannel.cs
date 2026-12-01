// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Buffers;
using System.Runtime.CompilerServices;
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
    private readonly FathomMetrics? _metrics;

    /// <summary>Create a channel.</summary>
    /// <param name="target">Whose values it carries.</param>
    /// <param name="exchange">The request/reply substrate beneath it.</param>
    /// <param name="codec">How a message becomes bytes.</param>
    /// <param name="ids">Where request ids come from; random by default.</param>
    /// <param name="logger">Where the wire is logged — PDUs out and in, varbinds at Trace; silent when <see langword="null"/>.</param>
    /// <param name="clock">The clock samples are stamped by; the system clock by default.</param>
    /// <param name="metrics">Where each PDU is counted; nothing when the host has no meter.</param>
    public SnmpChannel(SnmpTarget target, ISnmpExchange exchange, ISnmpCodec codec, IRequestIdSource? ids = null, ILogger? logger = null, TimeProvider? clock = null, FathomMetrics? metrics = null)
    {
        _metrics = metrics;
        _logger = logger ?? NullLogger.Instance;
        _clock = clock ?? TimeProvider.System;
        Target = target ?? throw new ArgumentNullException(nameof(target));
        _exchange = exchange ?? throw new ArgumentNullException(nameof(exchange));
        _codec = codec ?? throw new ArgumentNullException(nameof(codec));
        _ids = ids ?? RandomRequestIds.Shared;
    }

    /// <inheritdoc/>
    public SnmpTarget Target { get; }

    /// <inheritdoc/>
    public IAsyncEnumerable<SnmpVariableSample> GetAsync(
        IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(objects);
        // As many PDUs as it takes to fit, read as one GET; a tooBig is asked again for less, and remembered.
        return SnmpRequestBudget.GetAsync(
            [.. objects.Select(o => new Varbind(o.Oid, SnmpValue.Null))],
            _ => ValueTask.FromResult(SnmpRequestBudget.Unfragmented - Envelope()),
            (part, ct) => OnceAsync(PduType.GetRequest, part, ct),
            refused => _logger.OperationSplit(PduType.GetRequest, Target.ResolvedEndPoint, refused, 0),
            cancellationToken);
    }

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
        return OnceAsync(PduType.SetRequest, values, cancellationToken);
    }

    /// <inheritdoc/>
    public IAsyncEnumerable<SnmpVariableSample> GetNextAsync(
        IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(objects);
        return OnceAsync(PduType.GetNextRequest, [.. objects.Select(o => new Varbind(o.Oid, SnmpValue.Null))], cancellationToken);
    }

    /// <inheritdoc/>
    public IAsyncEnumerable<SnmpVariableSample> GetBulkAsync(
        IReadOnlyList<SnmpObjectReference> objects, int nonRepeaters, int maxRepetitions, CancellationToken cancellationToken = default)
    {
        RequireBulk(objects, nonRepeaters, maxRepetitions);
        if (Target.Version == SnmpVersion.V1) throw NoBulkAtV1(Target);
        return OnceAsync(
            PduType.GetBulkRequest, [.. objects.Select(o => new Varbind(o.Oid, SnmpValue.Null))], cancellationToken,
            maxRepetitions: maxRepetitions, nonRepeaters: nonRepeaters);
    }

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
    /// <b>Five ways a walk ends</b>, and every one of them is the agent telling us so. Three are read off a
    /// binding: an exception value, an OID outside the subtree, an OID that did not increase. The fourth is
    /// read off the <i>round trip</i> -- a reply that advanced the cursor by nothing, which includes the
    /// empty variable-binding list RFC 3416 §4.2.3 explicitly permits. Testing only the first three per
    /// binding meant an empty reply tested none of them and the loop re-sent the same request for ever, at
    /// full speed, which is a flood the manager aims at its own device (<c>HostilePeerTests</c>).
    /// </para>
    /// <para>
    /// The fifth belongs to v1 alone: RFC 1157 §4.1.3 has an agent answer a GETNEXT with no successor by
    /// refusing it, <c>noSuchName(2)</c>. That is the conformant end of every v1 walk, so it ends the
    /// enumeration rather than escaping as an error -- while any other error status, and the same status at
    /// v2c (which ends a walk with <c>endOfMibView</c> instead), still raises.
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
        var beyond = new StrongBox<bool>();
        return OrInstanceAsync(SubtreeAsync(root, beyond, cancellationToken), root, beyond, GetAsync, Target, cancellationToken);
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
            await foreach (SnmpVariableSample sample in get([root], cancellationToken).ConfigureAwait(false))
                if (!sample.Value.IsException) instance.Add(sample);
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
                    if (found.CompareTo(cursor) <= 0) { ended = true; break; }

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

            // A round trip that moved the cursor nowhere has nothing left to ask: asking again sends the
            // identical request and gets the identical answer.
            if (cursor.Equals(began)) yield break;
        }
    }

    // RFC 1157 §4.1.3: a v1 agent with no lexicographic successor refuses the GETNEXT rather than answering
    // it. Only v1, and only that status -- everything else is a real error the caller must see.
    private bool EndsAWalk(SnmpErrorException refused)
        => Target.Version == SnmpVersion.V1 && refused.ErrorStatus == SnmpErrorStatus.NoSuchName;

    /// <summary>
    /// One exchange, streamed. The reply's varbinds become samples as they are read, each stamped with the
    /// target — the first stamp of the journey up, and the reason a merged stream stays attributable.
    /// </summary>
    private async IAsyncEnumerable<SnmpVariableSample> OnceAsync(
        PduType type, IReadOnlyList<Varbind> bindings, [EnumeratorCancellation] CancellationToken cancellationToken, int maxRepetitions = 0, int nonRepeaters = 0)
    {
        SnmpRequestBudget.RequireSendable(bindings, Envelope, Target.ResolvedEndPoint);
        int requestId = _ids.NextId();
        var buffer = new ArrayBufferWriter<byte>();
        _codec.Encode(
            new SnmpMessage
            {
                Version = Target.Version,
                Community = Target.Community.Reveal(),
                // A GETBULK carries its repetitions where a response carries its error index (RFC 3416 §4.2.3).
                Pdu = type == PduType.GetBulkRequest
                    ? new Pdu { Type = type, RequestId = requestId, Varbinds = bindings, NonRepeaters = nonRepeaters, MaxRepetitions = maxRepetitions }
                    : new Pdu { Type = type, RequestId = requestId, Varbinds = bindings },
            },
            buffer);

        _logger.OperationStarted(type, Target.ResolvedEndPoint, bindings.Count, requestId);
        _metrics?.Read(Target.Name, type.ToString());
        ReadOnlyMemory<byte> reply = await _exchange
            .ExchangeAsync(buffer.WrittenMemory, requestId, Target.ResolvedEndPoint, Target.Timeout, cancellationToken)
            .ConfigureAwait(false);

        SnmpMessage response = _codec.Parse(reply);

        // An error status is the AGENT's answer — it heard the question and refused it — which is a
        // different fact from a timeout and must not arrive as one.
        if (response.Pdu.ErrorStatus != 0)
        {
            _logger.OperationError(type, Target.ResolvedEndPoint, response.Pdu.ErrorStatus, response.Pdu.ErrorIndex, requestId);
            throw new SnmpErrorException(response.Pdu.ErrorStatus, response.Pdu.ErrorIndex);
        }

        // RFC 3416 §4.2.1: a GET/SET response carries one binding per requested binding, in order. Checked
        // because the failure is otherwise silent -- nothing downstream can tell that result[0] is not the
        // object the caller asked for -- and because v1/v2c authenticate nothing, so "the peer" is anyone on
        // the path. The v3 channel has always done this; this is the same rule for the common versions.
        response.Pdu.RequireAnswers(type, bindings, Target.ResolvedEndPoint);

        _logger.OperationCompleted(type, Target.ResolvedEndPoint, response.Pdu.Varbinds.Count, requestId);
        DateTimeOffset at = _clock.GetUtcNow();
        foreach (Varbind varbind in response.Pdu.Varbinds)
        {
            if (_logger.IsEnabled(LogLevel.Trace)) _logger.VarbindReceived(Target.ResolvedEndPoint, varbind.Oid.ToString(), varbind.Value);   // the varbinds, only when asked
            yield return new SnmpVariableSample(varbind.Oid, varbind.Value, at) { Target = Target.Name };
        }
    }

    /// <inheritdoc/>
    /// <remarks>The exchange is shared across a target's channels, so a channel never closes it.</remarks>
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
