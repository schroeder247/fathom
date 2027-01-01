// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>An agent's tree, extended by its subagents</b> — what <see cref="SnmpAgentXMaster.Extend(ISnmpAgent)"/> returns.
/// Each request is split by who is authoritative for each object (RFC 2741 §7.2.1): the agent it extends where no
/// registration is, a subagent session where one is, the master's own objects where they are; and the answers are put
/// back together as one response, in the requester's version.
/// </summary>
/// <remarks>
/// <para>
/// <b>The agent decides whether there is an answer at all.</b> Every request is put to it — with no bindings when none
/// are its own — so an agent that refuses the principal (its community, say) refuses the request whole, subagents'
/// objects included, as it would have before it had any.
/// </para>
/// <para>
/// <b>Access is the requester's, everywhere.</b> A subagent knows nothing of who is asking (AgentX carries no
/// principal), so the master applies the request's read view to what subagents return — a GETNEXT steps over an object
/// outside it, as RFC 3415 §3.2 asks of a traversal — and its write view to what it would send them. The agent it extends
/// applies the same views itself, from the same request context.
/// </para>
/// <para>
/// <b>The middle speaks v2.</b> A v1 request is dispatched as v2c and its answer folded once, at the end: an exception
/// value becomes <c>noSuchName</c> at its binding, a Counter64 is stepped over (RFC 3584 §4.2.2.1), and an error echoes
/// the request's bindings, as RFC 1157 answers one.
/// </para>
/// </remarks>
internal sealed class AgentXMasterAgent(ISnmpAgent served, SnmpAgentXMaster master) : ISnmpAgent
{
    private readonly AgentXAgentResponder _served = new(served);

    // A traversal that crossed this many regions or stepped over this many objects for one request is going nowhere.
    private const int MaxSteps = 10_000;

    public async ValueTask<SnmpMessage?> HandleAsync(SnmpMessage request, SnmpRequestContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        PduType type = request.Pdu.Type;
        if (type is not (PduType.GetRequest or PduType.GetNextRequest or PduType.GetBulkRequest or PduType.SetRequest))
            return await served.HandleAsync(request, context, cancellationToken).ConfigureAwait(false);

        AgentXPartition partition = master.Registry.Partition(context.ContextName);

        // Every object a GET or a SET names is the agent's own: it answers as it would without the master.
        if (type is PduType.GetRequest or PduType.SetRequest && request.Pdu.Varbinds.All(asked => partition.Locate(asked.Oid).Region is null))
            return await served.HandleAsync(request, context, cancellationToken).ConfigureAwait(false);

        // The agent's word on whether this request is answered at all.
        SnmpMessage probe = request with { Pdu = request.Pdu with { Type = PduType.GetRequest, Varbinds = [] } };
        if (await served.HandleAsync(probe, context, cancellationToken).ConfigureAwait(false) is null) return null;

        if (type == PduType.GetBulkRequest && request.Version == SnmpVersion.V1)
            return Answer(request, request.Pdu with { Status = SnmpErrorStatus.GenErr, ErrorIndex = 0 });

        if (type == PduType.SetRequest && context.WriteView is null && served is SnmpAgent native)
            context = context with { WriteView = native.WritableFor(context) };

        var dispatch = new Dispatch(this, request, context, partition, master.NextTransaction());
        Pdu? answer = type switch
        {
            PduType.GetRequest => await dispatch.GetAsync(cancellationToken).ConfigureAwait(false),
            PduType.GetNextRequest => await dispatch.NextAsync(cancellationToken).ConfigureAwait(false),
            PduType.GetBulkRequest => await dispatch.BulkAsync(cancellationToken).ConfigureAwait(false),
            _ => await dispatch.SetAsync(cancellationToken).ConfigureAwait(false),
        };
        return answer is null ? null : Answer(request, ForVersion(answer, request));
    }

    private static SnmpMessage Answer(SnmpMessage request, Pdu answer) => request with { Pdu = answer with { Type = PduType.Response } };

    /// <summary>The answer in v1's vocabulary when the requester speaks v1 (see the remarks); as it is otherwise.</summary>
    private static Pdu ForVersion(Pdu answer, SnmpMessage request)
    {
        if (request.Version != SnmpVersion.V1) return answer;
        IReadOnlyList<Varbind> asked = request.Pdu.Varbinds;
        if (answer.Status == SnmpErrorStatus.AuthorizationError && answer.ErrorIndex == 0 && asked.Count > 0)
            return answer with { Status = SnmpErrorStatus.NoSuchName, ErrorIndex = 1, Varbinds = asked };
        for (int i = 0; i < answer.Varbinds.Count; i++)
            if (answer.Varbinds[i].Value.IsException)
                return answer with { Status = SnmpErrorStatus.NoSuchName, ErrorIndex = i + 1, Varbinds = asked };
        return answer.Status == SnmpErrorStatus.NoError ? answer : answer with { Varbinds = asked };
    }

    /// <summary>One request, being dispatched: its transaction, its partition, and the parts of it sent so far.</summary>
    private sealed class Dispatch(AgentXMasterAgent owner, SnmpMessage request, SnmpRequestContext context, AgentXPartition partition, uint transaction)
    {
        private readonly bool _v1 = request.Version == SnmpVersion.V1;

        private IAgentXResponder Responder(AgentXSpan span) => span.Region?.Responder ?? owner._served;

        private bool Visible(Oid oid) => context.ReadView?.Invoke(oid) ?? true;

        // How long the authority of a span has to answer (§7.2.1 item 4): its registration's word, its session's, or the master's.
        private TimeSpan Timeout(AgentXSpan span) => span.Region switch
        {
            { Timeout: > 0 } region => TimeSpan.FromSeconds(region.Timeout),
            { Session.Timeout: > 0 } region => TimeSpan.FromSeconds(region.Session.Timeout),
            _ => owner.Master.DefaultTimeout,
        };

        private AgentXRequest Request(TimeSpan timeout) => new(transaction, context.ContextName, request, context, timeout);

        /// <summary>The parts of a request bound for one responder: their positions in it, their ranges, and the longest of their timeouts.</summary>
        private sealed class Part(IAgentXResponder responder)
        {
            public IAgentXResponder Responder { get; } = responder;
            public List<int> Positions { get; } = [];
            public List<AgentXSearchRange> Ranges { get; } = [];
            public List<Varbind> Writes { get; } = [];
            public TimeSpan Timeout { get; set; }

            /// <summary>The position in the request an answer's 1-based index names; the part's first when the index names none of it.</summary>
            public int Position(int index) => (index >= 1 && index <= Positions.Count ? Positions[index - 1] : Positions[0]) + 1;
        }

        private static Part PartFor(List<Part> parts, IAgentXResponder responder)
        {
            Part? part = parts.Find(existing => ReferenceEquals(existing.Responder, responder));
            if (part is null) parts.Add(part = new Part(responder));
            return part;
        }

        private void Add(List<Part> parts, AgentXSpan span, int position, AgentXSearchRange range)
        {
            Part part = PartFor(parts, Responder(span));
            part.Positions.Add(position);
            part.Ranges.Add(range);
            part.Timeout = TimeSpanMax(part.Timeout, Timeout(span));
        }

        private static TimeSpan TimeSpanMax(TimeSpan a, TimeSpan b) => a > b ? a : b;

        // Of the parts that failed, the one failing earliest in the request: its status (an AgentX one is genErr, §7.2.5.2) at its position.
        private Pdu? Failure(List<Part> parts, AgentXAnswer?[] answers, Func<Part, AgentXAnswer, int> position)
        {
            (SnmpErrorStatus Status, int Index)? first = null;
            for (int p = 0; p < parts.Count; p++)
            {
                if (answers[p] is not { Succeeded: false } failed) continue;
                int at = position(parts[p], failed);
                if (first is null || at < first.Value.Index) first = (failed.Status, at);
            }
            return first is { } error ? request.Pdu with { Status = error.Status, ErrorIndex = error.Index } : null;
        }

        private Pdu Bounded(IReadOnlyList<Varbind> answers)
        {
            // GET and GETNEXT answer all or nothing (RFC 3416 §4.2.1, §4.2.2): too large to send is tooBig with no bindings.
            var budget = new SnmpAnswerBuilder(context.MaxResponseSize);
            foreach (Varbind answer in answers) budget.TryAdd(answer);
            return budget.Overflowed
                ? request.Pdu with { Status = SnmpErrorStatus.TooBig, ErrorIndex = 0, Varbinds = [] }
                : request.Pdu with { ErrorStatus = 0, ErrorIndex = 0, Varbinds = [.. answers] };
        }

        /// <summary>
        /// A GET (§7.2.1.1): each binding to the region containing it, all of them at once; an object outside the
        /// requester's view is <c>noSuchObject</c> without being asked for, so the answer cannot tell it from one that
        /// does not exist.
        /// </summary>
        public async ValueTask<Pdu?> GetAsync(CancellationToken cancellationToken)
        {
            IReadOnlyList<Varbind> asked = request.Pdu.Varbinds;
            var answers = new Varbind[asked.Count];
            var parts = new List<Part>();
            for (int i = 0; i < asked.Count; i++)
            {
                Oid oid = asked[i].Oid;
                AgentXSpan span = partition.Locate(oid);
                if (span.Region is not null && !Visible(oid)) answers[i] = new Varbind(oid, SnmpValue.Exception(SmiType.NoSuchObject));
                else Add(parts, span, i, new AgentXSearchRange(oid, Include: false, default));
            }

            AgentXAnswer?[] results = await Task.WhenAll(parts.Select(part => part.Responder.GetAsync(Request(part.Timeout), part.Ranges, cancellationToken).AsTask())).ConfigureAwait(false);
            if (results.Any(result => result is null)) return null;
            if (Failure(parts, results, (part, failed) => part.Position(failed.Index)) is { } failure) return failure;

            for (int p = 0; p < parts.Count; p++)
            {
                IReadOnlyList<Varbind> got = results[p]!.Value.Varbinds;
                for (int k = 0; k < parts[p].Positions.Count; k++)
                {
                    int i = parts[p].Positions[k];
                    Varbind answer = k < got.Count ? got[k] : new Varbind(asked[i].Oid, SnmpValue.Exception(SmiType.NoSuchObject));
                    // A Counter64 has no v1 spelling, so to a v1 requester it does not exist (RFC 3584 §4.2.2.1).
                    answers[i] = _v1 && answer.Value.Type == SmiType.Counter64
                        ? new Varbind(asked[i].Oid, SnmpValue.Exception(SmiType.NoSuchObject))
                        : new Varbind(asked[i].Oid, answer.Value);
                }
            }
            return Bounded(answers);
        }

        public async ValueTask<Pdu?> NextAsync(CancellationToken cancellationToken)
        {
            Oid[] starts = [.. request.Pdu.Varbinds.Select(asked => asked.Oid)];
            (bool declined, Pdu? failure, Varbind[] found) = await SuccessorsAsync(starts, 0, cancellationToken).ConfigureAwait(false);
            if (declined) return null;
            return failure ?? Bounded(found);
        }

        /// <summary>
        /// The first visible successor of each start (§7.2.1.2, §7.2.5.3): asked of the region the start is in, bounded by
        /// that region's end; where a region has nothing more, asked of the next region from its first OID, until a
        /// successor is found or the regions run out.
        /// </summary>
        private async ValueTask<(bool Declined, Pdu? Failure, Varbind[] Found)> SuccessorsAsync(Oid[] starts, int offset, CancellationToken cancellationToken)
        {
            var found = new Varbind?[starts.Length];
            var from = new (Oid Oid, bool Include, AgentXSpan Span)[starts.Length];
            for (int i = 0; i < starts.Length; i++) from[i] = (starts[i], false, partition.Locate(starts[i]));

            for (int step = 0; found.Any(answer => answer is null); step++)
            {
                if (step > MaxSteps) return (false, request.Pdu with { Status = SnmpErrorStatus.GenErr, ErrorIndex = offset + 1 }, []);
                var parts = new List<Part>();
                for (int i = 0; i < starts.Length; i++)
                    if (found[i] is null) Add(parts, from[i].Span, i, new AgentXSearchRange(from[i].Oid, from[i].Include, from[i].Span.End));

                AgentXAnswer?[] results = await Task.WhenAll(parts.Select(part => part.Responder.GetNextAsync(Request(part.Timeout), part.Ranges, cancellationToken).AsTask())).ConfigureAwait(false);
                if (results.Any(result => result is null)) return (true, null, []);
                if (Failure(parts, results, (part, failed) => offset + part.Position(failed.Index)) is { } failure) return (false, failure, []);

                for (int p = 0; p < parts.Count; p++)
                {
                    IReadOnlyList<Varbind> got = results[p]!.Value.Varbinds;
                    for (int k = 0; k < parts[p].Positions.Count; k++)
                    {
                        int i = parts[p].Positions[k];
                        (Oid at, bool include, AgentXSpan span) = from[i];
                        Varbind? next = k < got.Count ? got[k] : null;
                        if (next is not { } successor || successor.Value.IsException || !Within(span, at, include, successor.Oid))
                        {
                            // The region has nothing more after this point: on to the next one, from its first OID (§7.2.5.3).
                            if (partition.TryNext(span, out AgentXSpan following)) from[i] = (following.Start, true, following);
                            else found[i] = AgentXAgentResponder.EndOfMibView(starts[i]);
                        }
                        else if ((span.Region is not null && !Visible(successor.Oid)) || (_v1 && successor.Value.Type == SmiType.Counter64))
                        {
                            from[i] = (successor.Oid, false, span);                              // stepped over, and the search goes on
                        }
                        else
                        {
                            found[i] = successor;
                        }
                    }
                }
            }
            return (false, null, [.. found.Select(answer => answer!.Value)]);
        }

        // Whether a successor is one this region may give for a search from `at`: after it (or it, when included), and
        // before the region's end. One that is not -- a subagent ignoring the range -- is not authoritative there.
        private static bool Within(AgentXSpan span, Oid at, bool include, Oid successor)
            => (include ? successor >= at : successor > at) && (!span.Bounded || successor < span.End);

        /// <summary>
        /// A GETBULK (§7.2.1.3): the non-repeaters as a GETNEXT; each repeater a column, asked of its region as a GetBulk
        /// for as much of the column as is still wanted, and continued in the next region where one runs out. Laid out as
        /// RFC 3416 §4.2.3 lays it out and cut at the requester's size budget — a GETBULK may answer with fewer bindings.
        /// </summary>
        public async ValueTask<Pdu?> BulkAsync(CancellationToken cancellationToken)
        {
            IReadOnlyList<Varbind> asked = request.Pdu.Varbinds;
            int n = Math.Clamp(request.Pdu.ErrorStatus, 0, asked.Count);
            int r = asked.Count - n;
            // No more repetitions than the response could carry: a binding is at least six octets.
            int m = r == 0 ? 0 : Math.Min(Math.Max(request.Pdu.ErrorIndex, 0), Math.Max(1, context.MaxResponseSize / 6 / r));

            Oid[] all = [.. asked.Select(binding => binding.Oid)];
            (bool declined, Pdu? failure, Varbind[] nonRepeaters) = await SuccessorsAsync(all[..n], 0, cancellationToken).ConfigureAwait(false);
            if (declined) return null;
            if (failure is not null) return failure;

            if (r == 0 || m == 0) return Lay(nonRepeaters, [], 0, []);

            var columns = new List<Varbind>[r];
            var from = new (Oid Oid, bool Include, AgentXSpan Span)[r];
            bool[] done = new bool[r];
            for (int s = 0; s < r; s++)
            {
                columns[s] = [];
                from[s] = (all[n + s], false, partition.Locate(all[n + s]));
            }

            for (int step = 0; done.Contains(false); step++)
            {
                if (step > MaxSteps) return request.Pdu with { Status = SnmpErrorStatus.GenErr, ErrorIndex = n + 1 };
                var parts = new List<Part>();
                for (int s = 0; s < r; s++)
                    if (!done[s]) Add(parts, from[s].Span, s, new AgentXSearchRange(from[s].Oid, from[s].Include, from[s].Span.End));

                AgentXAnswer?[] results = await Task.WhenAll(parts.Select(part =>
                    part.Responder.GetBulkAsync(Request(part.Timeout), 0, m - part.Positions.Min(s => columns[s].Count), part.Ranges, cancellationToken).AsTask())).ConfigureAwait(false);
                if (results.Any(result => result is null)) return null;
                if (Failure(parts, results, (part, failed) => n + part.Position(failed.Index)) is { } failed) return failed;

                for (int p = 0; p < parts.Count; p++)
                {
                    List<int> columnsAsked = parts[p].Positions;
                    IReadOnlyList<Varbind> got = results[p]!.Value.Varbinds;
                    bool[] stopped = new bool[columnsAsked.Count];
                    bool[] moved = new bool[columnsAsked.Count];
                    for (int k = 0; k < got.Count; k++)
                    {
                        int c = k % columnsAsked.Count;
                        int s = columnsAsked[c];
                        if (stopped[c] || done[s]) continue;
                        (Oid at, bool include, AgentXSpan span) = from[s];
                        Varbind next = got[k];
                        moved[c] = true;
                        if (next.Value.IsException || !Within(span, at, include, next.Oid))
                        {
                            stopped[c] = true;
                            if (partition.TryNext(span, out AgentXSpan following)) from[s] = (following.Start, true, following);
                            else done[s] = true;
                            continue;
                        }
                        from[s] = (next.Oid, false, span);
                        if (span.Region is not null && !Visible(next.Oid)) continue;          // stepped over
                        columns[s].Add(next);
                        if (columns[s].Count >= m) done[s] = true;
                    }
                    // An answer that said nothing of a column has nothing for it in this region: a GetBulk ends at its first
                    // row of nothing but endOfMibView (§7.2.3.3), and leaves that row out when it is the first. On to the
                    // next region -- which also bounds the search, since the regions run out.
                    for (int c = 0; c < columnsAsked.Count; c++)
                    {
                        int s = columnsAsked[c];
                        if (moved[c] || done[s]) continue;
                        if (partition.TryNext(from[s].Span, out AgentXSpan following)) from[s] = (following.Start, true, following);
                        else done[s] = true;
                    }
                }
            }

            return Lay(nonRepeaters, columns, m, all[n..]);
        }

        /// <summary>
        /// RFC 3416 §4.2.3's layout: the non-repeaters, then row by row, a finished column holding its place with
        /// endOfMibView, ending at the first row with nothing left in it; and the first binding that does not fit the
        /// requester's budget ends the response.
        /// </summary>
        private Pdu Lay(Varbind[] nonRepeaters, List<Varbind>[] columns, int repetitions, Oid[] repeated)
        {
            var budget = new SnmpAnswerBuilder(context.MaxResponseSize);
            bool full = false;
            foreach (Varbind answer in nonRepeaters)
            {
                full = !budget.TryAdd(answer);
                if (full) break;
            }
            for (int i = 0; i < repetitions && !full; i++)
            {
                bool terminal = columns.All(column => column.Count <= i);
                for (int s = 0; s < columns.Length && !full; s++)
                {
                    Varbind cell = i < columns[s].Count
                        ? columns[s][i]
                        : AgentXAgentResponder.EndOfMibView(columns[s].Count > 0 ? columns[s][^1].Oid : repeated[s]);
                    full = !budget.TryAdd(cell);
                }
                if (terminal) break;
            }
            return request.Pdu with { ErrorStatus = 0, ErrorIndex = 0, Varbinds = [.. budget.ToVarbinds()] };
        }

        /// <summary>
        /// A SET (§7.2.1.4, §7.2.5.4–§7.2.5.6): access judged first, for objects the extended agent does not hold; then each
        /// authority tests its part, all commit when all tested, and all undo when one could not commit. One SET at a time
        /// through the master, as §7.2.4 lets a subagent assume.
        /// </summary>
        public async ValueTask<Pdu?> SetAsync(CancellationToken cancellationToken)
        {
            IReadOnlyList<Varbind> writes = request.Pdu.Varbinds;
            var parts = new List<Part>();
            for (int i = 0; i < writes.Count; i++)
            {
                AgentXSpan span = partition.Locate(writes[i].Oid);
                if (span.Region is not null)
                {
                    // A subagent learns nothing of the principal, so the master grants or refuses its objects: a requester
                    // no layer granted a write view is refused whole, before anything about the objects is disclosed.
                    if (context.WriteView is not { } writable) return request.Pdu with { Status = SnmpErrorStatus.AuthorizationError, ErrorIndex = 0 };
                    if (!writable(writes[i].Oid)) return request.Pdu with { Status = SnmpErrorStatus.NoAccess, ErrorIndex = i + 1 };
                }
                Part part = PartFor(parts, Responder(span));
                part.Positions.Add(i);
                part.Writes.Add(writes[i]);
                part.Timeout = TimeSpanMax(part.Timeout, Timeout(span));
            }

            // The answer to a SET is its own bindings (RFC 3416 §4.2.5); one that cannot be sent is refused before it is made.
            var echoed = new SnmpAnswerBuilder(context.MaxResponseSize);
            foreach (Varbind write in writes) echoed.TryAdd(write);
            if (echoed.Overflowed) return request.Pdu with { Status = SnmpErrorStatus.TooBig, ErrorIndex = 0, Varbinds = [] };

            await owner.Master.Sets.WaitAsync(cancellationToken).ConfigureAwait(false);
            bool undo = false;
            bool finished = false;
            try
            {
                AgentXAnswer?[] tested = await Task.WhenAll(parts.Select(part => part.Responder.TestSetAsync(Request(part.Timeout), part.Writes, cancellationToken).AsTask())).ConfigureAwait(false);
                bool declined = tested.Any(result => result is null);
                Pdu? refused = declined ? null : Failure(parts, tested, (part, failed) => part.Position(failed.Index));
                if (declined || refused is not null) return refused;

                // Once commit starts, complete the protocol even if the caller leaves.
                cancellationToken.ThrowIfCancellationRequested();
                undo = true;
                AgentXAnswer?[] committed = [.. await Task.WhenAll(parts.Select(part => part.Responder.CommitSetAsync(Request(part.Timeout), CancellationToken.None).AsTask())).ConfigureAwait(false)];
                if (Failure(parts, committed, (part, failed) => part.Position(failed.Index)) is { } commitFailed)
                {
                    finished = true;  // UndoSet is terminal, with no subsequent CleanupSet.
                    AgentXAnswer?[] undone = [.. await Task.WhenAll(parts.Select(part => part.Responder.UndoSetAsync(Request(part.Timeout), CancellationToken.None).AsTask())).ConfigureAwait(false)];
                    // RFC 2741 §7.2.5.5 covers every session sent CommitSet, including the
                    // one reporting failure. Any incomplete undo leaves the whole SET uncertain.
                    if (Array.Exists(undone, result => result is not { Succeeded: true }))
                    {
                        owner.Master.Logger.UndoFailed(nameof(SnmpErrorStatus.UndoFailed));
                        return request.Pdu with { Status = SnmpErrorStatus.UndoFailed, ErrorIndex = 0 };
                    }
                    return commitFailed;
                }

                undo = false;
                return request.Pdu with { ErrorStatus = 0, ErrorIndex = 0 };
            }
            finally
            {
                try
                {
                    if (!finished)
                    {
                        if (undo)
                            await Task.WhenAll(parts.Select(part => part.Responder.UndoSetAsync(Request(part.Timeout), CancellationToken.None).AsTask())).ConfigureAwait(false);
                        else
                            await CleanupAsync(parts).ConfigureAwait(false);
                    }
                }
                finally { owner.Master.Sets.Release(); }
            }
        }

        private async ValueTask CleanupAsync(List<Part> parts)
            => await Task.WhenAll(parts.Select(part => part.Responder.CleanupSetAsync(Request(part.Timeout), CancellationToken.None).AsTask())).ConfigureAwait(false);
    }

    private SnmpAgentXMaster Master => master;
}
