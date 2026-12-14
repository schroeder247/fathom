// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Collections.Concurrent;
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// One SNMP request as AgentX carries it to whoever answers part of it: the transaction every PDU for the request
/// shares (RFC 2741 §6.1), its context, and — for an answerer in this process — the request and its security facts,
/// so the agent answering sees the requester's views exactly as it would have over UDP.
/// </summary>
/// <param name="TransactionId">The request's transaction, the same on every PDU sent for it.</param>
/// <param name="Context">The context, empty for the default one.</param>
/// <param name="Message">The SNMP request as it arrived.</param>
/// <param name="Snmp">The request's security and dispatch facts.</param>
/// <param name="Timeout">How long a subagent has to answer this part of it (§7.2.1 item 4).</param>
internal sealed record AgentXRequest(uint TransactionId, string Context, SnmpMessage Message, SnmpRequestContext Snmp, TimeSpan Timeout);

/// <summary>
/// An answer in AgentX's terms (RFC 2741 §6.2.16): the bindings, or the error and the 1-based position of the range
/// or binding it concerns.
/// </summary>
internal readonly record struct AgentXAnswer(SnmpErrorStatus Status, int Index, IReadOnlyList<Varbind> Varbinds)
{
    public bool Succeeded => Status == SnmpErrorStatus.NoError;

    public static AgentXAnswer Of(IReadOnlyList<Varbind> varbinds) => new(SnmpErrorStatus.NoError, 0, varbinds);

    public static AgentXAnswer Failed(SnmpErrorStatus status, int index) => new(status, index, []);

    /// <summary>
    /// A part of the request no answer came for in time, or whose connection ended: <c>genErr</c> (§7.2.5.1), at the
    /// first of its bindings, since none of them can be told apart from the others.
    /// </summary>
    public static AgentXAnswer Unanswered => new(SnmpErrorStatus.GenErr, 1, []);
}

/// <summary>
/// <b>Whoever answers part of the OID space</b>, in AgentX's verbs: a subagent session over its socket, the agent the
/// master decorates, the master's own objects. The master dispatches to all three alike, so its rules — what is
/// authoritative where, how a GETNEXT crosses from one region to the next, the four phases of a SET — are written
/// once and hold for the agent it runs in as much as for any subagent.
/// </summary>
internal interface IAgentXResponder
{
    /// <summary>The objects at each range's start (§7.2.3.1); <see langword="null"/> when the answerer declines the request, as an agent refusing a community does.</summary>
    ValueTask<AgentXAnswer?> GetAsync(AgentXRequest request, IReadOnlyList<AgentXSearchRange> ranges, CancellationToken cancellationToken);

    /// <summary>The first object in each range (§7.2.3.2), or <c>endOfMibView</c> named by its start.</summary>
    ValueTask<AgentXAnswer?> GetNextAsync(AgentXRequest request, IReadOnlyList<AgentXSearchRange> ranges, CancellationToken cancellationToken);

    /// <summary>The bulk layout of §7.2.3.3 over the ranges.</summary>
    ValueTask<AgentXAnswer?> GetBulkAsync(AgentXRequest request, int nonRepeaters, int maxRepetitions, IReadOnlyList<AgentXSearchRange> ranges, CancellationToken cancellationToken);

    /// <summary>Validate a write and hold what committing it needs (§7.2.4.1).</summary>
    ValueTask<AgentXAnswer?> TestSetAsync(AgentXRequest request, IReadOnlyList<Varbind> varbinds, CancellationToken cancellationToken);

    /// <summary>Make the tested write (§7.2.4.2).</summary>
    ValueTask<AgentXAnswer> CommitSetAsync(AgentXRequest request, CancellationToken cancellationToken);

    /// <summary>Take a committed write back (§7.2.4.3).</summary>
    ValueTask<AgentXAnswer> UndoSetAsync(AgentXRequest request, CancellationToken cancellationToken);

    /// <summary>Release what the write held (§7.2.4.4); no answer is sent for it.</summary>
    ValueTask CleanupSetAsync(AgentXRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// <b>Any <see cref="ISnmpAgent"/>, answering in AgentX's verbs.</b> The subagent role serves an agent this way to a
/// master; the master serves the agent it decorates, and its own objects, the same way. An agent answers SNMP's verbs,
/// which know no ranges and no phases, so this is where the two meet: a search range's end is a bound on what the
/// agent's GETNEXT may return, a start the range includes is a GET first, and the four phases of a SET are the agent's
/// one atomic SET and its undoing.
/// </summary>
/// <remarks>
/// <para>
/// <b>The write is made at TestSet.</b> An agent validates and applies in one call (RFC 3416 §4.2.5 is all or nothing
/// within it), so testing it is applying it; what TestSet holds is the values it replaced, and an UndoSet — or a
/// CleanupSet that comes without a commit, because another part of the request failed its test — writes them back.
/// The cost is a moment in which the new values are visible before the master commits; the gain is that a wrong
/// type or value is refused at TestSet with its own error, as §7.2.4.1 asks, rather than surfacing as
/// <c>commitFailed</c>.
/// </para>
/// <para>
/// The agent is asked at the version it was asked at, except that a v1 request is asked as v2c: the master decides
/// for the whole request what a v1 requester is told, and an agent that folded its own part into v1's vocabulary
/// would leave nothing to decide with.
/// </para>
/// </remarks>
internal sealed class AgentXAgentResponder(ISnmpAgent agent) : IAgentXResponder
{
    // What a write replaced, by transaction, until it is committed and cleaned up or undone.
    private readonly ConcurrentDictionary<uint, Write> _writes = new();

    private sealed class Write(IReadOnlyList<Varbind> replaced)
    {
        public IReadOnlyList<Varbind> Replaced { get; } = replaced;
        public bool Committed { get; set; }
    }

    // A sub-request's answer is measured by the master once, for the whole response; the part the agent is asked for
    // is not held to the whole budget on its own.
    private const int Unbounded = 1 << 24;

    /// <summary>The agent itself, for a master deciding whether a request is answered at all.</summary>
    public ISnmpAgent Agent => agent;

    private async ValueTask<Pdu?> AskAsync(AgentXRequest request, PduType type, IReadOnlyList<Varbind> varbinds, CancellationToken cancellationToken, int nonRepeaters = 0, int maxRepetitions = 0)
    {
        SnmpMessage asked = request.Message with
        {
            Version = request.Message.Version == SnmpVersion.V1 ? SnmpVersion.V2c : request.Message.Version,
            Pdu = new Pdu
            {
                Type = type,
                RequestId = request.Message.Pdu.RequestId,
                ErrorStatus = nonRepeaters,
                ErrorIndex = maxRepetitions,
                Varbinds = varbinds,
            },
        };
        SnmpMessage? answer = await agent.HandleAsync(asked, request.Snmp with { MaxResponseSize = Unbounded }, cancellationToken).ConfigureAwait(false);
        return answer?.Pdu;
    }

    private static Varbind[] Names(IEnumerable<Oid> oids) => [.. oids.Select(oid => new Varbind(oid, SnmpValue.Null))];

    private static AgentXAnswer Failed(Pdu answer, int[] positions)
        => AgentXAnswer.Failed(
            (SnmpErrorStatus)answer.ErrorStatus,
            answer.ErrorIndex >= 1 && answer.ErrorIndex <= positions.Length ? positions[answer.ErrorIndex - 1] + 1 : 0);

    public async ValueTask<AgentXAnswer?> GetAsync(AgentXRequest request, IReadOnlyList<AgentXSearchRange> ranges, CancellationToken cancellationToken)
    {
        if (await AskAsync(request, PduType.GetRequest, Names(ranges.Select(range => range.Start)), cancellationToken).ConfigureAwait(false) is not { } answer)
            return null;
        if (answer.ErrorStatus != 0) return Failed(answer, [.. Enumerable.Range(0, ranges.Count)]);
        return answer.Varbinds.Count == ranges.Count
            ? AgentXAnswer.Of(answer.Varbinds)
            : AgentXAnswer.Failed(SnmpErrorStatus.GenErr, 1);
    }

    public async ValueTask<AgentXAnswer?> GetNextAsync(AgentXRequest request, IReadOnlyList<AgentXSearchRange> ranges, CancellationToken cancellationToken)
    {
        var found = new Varbind?[ranges.Count];
        (bool declined, AgentXAnswer? failed) = await FirstAsync(request, ranges, [.. Enumerable.Range(0, ranges.Count)], found, cancellationToken).ConfigureAwait(false);
        if (declined) return null;
        return failed ?? AgentXAnswer.Of([.. found.Select(varbind => varbind!.Value)]);
    }

    /// <summary>
    /// The first object of each named range, into <paramref name="found"/>: a GET of the starts the ranges include, then a
    /// GETNEXT of the rest, each held to its range's end. Whether the agent declined the request, or the failure it
    /// answered with; neither when every range was answered.
    /// </summary>
    private async ValueTask<(bool Declined, AgentXAnswer? Failure)> FirstAsync(AgentXRequest request, IReadOnlyList<AgentXSearchRange> ranges, int[] which, Varbind?[] found, CancellationToken cancellationToken)
    {
        int[] included = [.. which.Where(i => ranges[i].Include)];
        if (included.Length > 0)
        {
            if (await AskAsync(request, PduType.GetRequest, Names(included.Select(i => ranges[i].Start)), cancellationToken).ConfigureAwait(false) is not { } held)
                return (true, null);
            if (held.ErrorStatus != 0) return (false, Failed(held, included));
            for (int k = 0; k < included.Length && k < held.Varbinds.Count; k++)
                if (!held.Varbinds[k].Value.IsException && ranges[included[k]].Before(held.Varbinds[k].Oid))
                    found[included[k]] = held.Varbinds[k];
        }

        int[] next = [.. which.Where(i => found[i] is null)];
        if (next.Length == 0) return (false, null);
        if (await AskAsync(request, PduType.GetNextRequest, Names(next.Select(i => ranges[i].Start)), cancellationToken).ConfigureAwait(false) is not { } after)
            return (true, null);
        if (after.ErrorStatus != 0) return (false, Failed(after, next));
        for (int k = 0; k < next.Length; k++)
        {
            AgentXSearchRange range = ranges[next[k]];
            found[next[k]] = k < after.Varbinds.Count && after.Varbinds[k] is { Value.IsException: false } successor && range.Before(successor.Oid)
                ? successor
                : EndOfMibView(range.Start);
        }
        return (false, null);
    }

    public async ValueTask<AgentXAnswer?> GetBulkAsync(AgentXRequest request, int nonRepeaters, int maxRepetitions, IReadOnlyList<AgentXSearchRange> ranges, CancellationToken cancellationToken)
    {
        int n = Math.Clamp(nonRepeaters, 0, ranges.Count);
        int r = ranges.Count - n;
        var found = new Varbind?[ranges.Count];

        // The non-repeaters are a GETNEXT each (§7.2.3.3), and so is the first repetition of every column.
        (bool declined, AgentXAnswer? failed) = await FirstAsync(request, ranges, [.. Enumerable.Range(0, ranges.Count)], found, cancellationToken).ConfigureAwait(false);
        if (declined) return null;
        if (failed is not null) return failed;
        var answer = new List<Varbind>(n + (r * Math.Max(maxRepetitions, 0)));
        for (int i = 0; i < n; i++) answer.Add(found[i]!.Value);
        if (r == 0 || maxRepetitions <= 0) return AgentXAnswer.Of(answer);

        // The rest of each column is the agent's own GETBULK from its first object, each column held to its range's end.
        var columns = new List<Varbind>[r];
        bool[] ended = new bool[r];
        for (int s = 0; s < r; s++)
        {
            Varbind first = found[n + s]!.Value;
            columns[s] = first.Value.Type == SmiType.EndOfMibView ? [] : [first];
            ended[s] = columns[s].Count == 0;
        }

        int[] open = [.. Enumerable.Range(0, r).Where(s => !ended[s])];
        if (maxRepetitions > 1 && open.Length > 0)
        {
            if (await AskAsync(request, PduType.GetBulkRequest, [.. open.Select(s => columns[s][0])], cancellationToken, 0, maxRepetitions - 1).ConfigureAwait(false) is not { } bulk)
                return null;
            if (bulk.ErrorStatus != 0) return Failed(bulk, [.. open.Select(s => n + s)]);
            for (int k = 0; k < bulk.Varbinds.Count; k++)
            {
                int s = open[k % open.Length];
                if (ended[s] || columns[s].Count >= maxRepetitions) continue;
                Varbind next = bulk.Varbinds[k];
                if (next.Value.IsException || !ranges[n + s].Before(next.Oid)) ended[s] = true;
                else columns[s].Add(next);
            }
        }

        // The layout of §7.2.3.3: row by row, a finished column holding its place with endOfMibView named by its last
        // object, ending at the first row with nothing left in it -- or at the first a column could not complete.
        for (int i = 0; i < maxRepetitions; i++)
        {
            bool any = false;
            var row = new Varbind[r];
            for (int s = 0; s < r; s++)
            {
                if (i < columns[s].Count)
                {
                    row[s] = columns[s][i];
                    any = true;
                }
                else if (ended[s] || columns[s].Count >= maxRepetitions)
                {
                    row[s] = EndOfMibView(columns[s].Count > 0 ? columns[s][^1].Oid : ranges[n + s].Start);
                }
                else
                {
                    return AgentXAnswer.Of(answer);                                          // the agent stopped short: a constraint, not an end
                }
            }
            if (!any) break;
            answer.AddRange(row);
        }
        return AgentXAnswer.Of(answer);
    }

    public async ValueTask<AgentXAnswer?> TestSetAsync(AgentXRequest request, IReadOnlyList<Varbind> varbinds, CancellationToken cancellationToken)
    {
        int[] all = [.. Enumerable.Range(0, varbinds.Count)];
        if (await AskAsync(request, PduType.GetRequest, Names(varbinds.Select(write => write.Oid)), cancellationToken).ConfigureAwait(false) is not { } before)
            return null;

        // What the write will replace: the values held now. An object the write creates has nothing to go back to, and an
        // agent has no verb for un-creating it; it stays, and an undo reports what it could not restore.
        Varbind[] replaced = before.Status == SnmpErrorStatus.NoError ? [.. before.Varbinds] : [];
        if (await AskAsync(request, PduType.SetRequest, varbinds, cancellationToken).ConfigureAwait(false) is not { } written)
            return null;
        if (written.ErrorStatus != 0) return Failed(written, all);
        _writes[request.TransactionId] = new Write(replaced);
        return AgentXAnswer.Of([]);
    }

    public ValueTask<AgentXAnswer> CommitSetAsync(AgentXRequest request, CancellationToken cancellationToken)
    {
        if (_writes.TryGetValue(request.TransactionId, out Write? write)) write.Committed = true;
        return ValueTask.FromResult(AgentXAnswer.Of([]));
    }

    public async ValueTask<AgentXAnswer> UndoSetAsync(AgentXRequest request, CancellationToken cancellationToken)
        => _writes.TryRemove(request.TransactionId, out Write? write)
            ? await RestoreAsync(request, write, cancellationToken).ConfigureAwait(false)
            : AgentXAnswer.Of([]);

    public async ValueTask CleanupSetAsync(AgentXRequest request, CancellationToken cancellationToken)
    {
        // Cleaned up without a commit: the master is abandoning a write this agent already made, so it goes back.
        if (_writes.TryRemove(request.TransactionId, out Write? write) && !write.Committed)
            await RestoreAsync(request, write, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<AgentXAnswer> RestoreAsync(AgentXRequest request, Write write, CancellationToken cancellationToken)
    {
        Varbind[] restorable = [.. write.Replaced.Where(held => !held.Value.IsException)];
        if (restorable.Length == 0) return AgentXAnswer.Of([]);
        Pdu? restored = await AskAsync(request, PduType.SetRequest, restorable, cancellationToken).ConfigureAwait(false);
        return restored is { ErrorStatus: 0 } && restorable.Length == write.Replaced.Count
            ? AgentXAnswer.Of([])
            : AgentXAnswer.Failed(SnmpErrorStatus.UndoFailed, restored is { ErrorIndex: > 0 } ? restored.ErrorIndex : 0);
    }

    internal static Varbind EndOfMibView(Oid name) => new(name, SnmpValue.Exception(SmiType.EndOfMibView));
}
