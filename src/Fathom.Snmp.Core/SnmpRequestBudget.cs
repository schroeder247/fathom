// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Runtime.CompilerServices;
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>A GET is as many PDUs as it takes to fit, and reads as one.</b> Batching every object into one PDU is the
/// efficient thing (CONVENTIONS §0) right up to the size a message can travel at — and past it, one PDU was a
/// GET that could not succeed: an agent that built a response its host would not send stayed silent, and the
/// manager reported a device that "did not answer"; a request past what UDP carries threw the socket's own
/// "Message too long" through every caller. Both v1/v2c and v3 channels ask through this one loop.
/// </summary>
/// <remarks>
/// <para>
/// <b>The budget is the protocol's, in bytes, not a count of objects.</b> A message is sized by
/// <see cref="Varbind.EncodedLength"/> — the encoder's own arithmetic, the same the agent side's
/// <c>SnmpAnswerBuilder</c> spends a response budget by — against <see cref="Unfragmented"/>: RFC 3417 §3.1's
/// 1472 bytes, the largest UDP payload an Ethernet path carries without fragmenting, and the size Fathom's own
/// agent budgets a v1/v2c answer at. v1/v2c carry no size negotiation, so that is the whole budget there; at v3
/// the engine names the most it accepts (<c>msgMaxSize</c>, RFC 3412 §6.2) and the smaller of the two wins.
/// A response is at least as large as its request, so a request that fragments is a response that does too.
/// </para>
/// <para>
/// <b>A refusal is remembered, as a walk remembers.</b> When the agent answers <c>tooBig</c> (RFC 3416 §4.2.1)
/// or this host will not send the datagram (<see cref="SnmpMessageSizeException"/>), the budget halves to half
/// of what was refused and <i>stays</i> halved for the rest of the GET: what the agent refused once it will
/// refuse again, and asking the remaining objects in the size that fitted costs no further refusals. One
/// binding still refused is the caller's to see. A SET never comes here: RFC 3416 §4.2.5 makes it one
/// transaction, and two PDUs would be two.
/// </para>
/// <para>
/// <b>The parts are asked one after another, and their answers yielded in request order</b>, so the caller
/// meets exactly the stream one GET would have produced (RFC 3416 §4.2.1's order, kept across PDUs). Serial
/// rather than concurrent because the parts share one agent, which is the thing the budget is protecting.
/// </para>
/// <para>
/// Hand-written because nothing in .NET packs by a running byte total: <c>Enumerable.Chunk</c> cuts by count,
/// and a count is the wrong unit — an object's cost is its OID, which runs from a few bytes to hundreds.
/// </para>
/// </remarks>
internal static class SnmpRequestBudget
{
    /// <summary>RFC 3417 §3.1: the message size every manager should expect to cross a path unfragmented.</summary>
    public const int Unfragmented = SnmpRequestContext.RecommendedMaxResponseSize;

    /// <summary>The most one UDP datagram carries over IPv4 (65,535 less the IP and UDP headers): no SNMP message over UDP is larger.</summary>
    public const int Datagram = 65507;

    /// <summary>
    /// Refuse, before encoding, a request no datagram can carry — a SET of a value larger than UDP, one binding
    /// past every budget — as the <see cref="SnmpMessageSizeException"/> the socket would have caused, rather
    /// than letting the encoder overflow its buffer and say so in ASN.1's words.
    /// </summary>
    /// <param name="bindings">The request's bindings.</param>
    /// <param name="envelope">What the message costs around them; asked only when the bindings come near the limit.</param>
    /// <param name="endPoint">Where it was to be sent.</param>
    public static void RequireSendable(IReadOnlyList<Varbind> bindings, Func<int> envelope, System.Net.EndPoint endPoint)
    {
        int size = Size(bindings);
        if (size > Datagram / 2 && size + envelope() is var whole && whole > Datagram)
            throw new SnmpMessageSizeException(whole, endPoint, null);
    }

    /// <summary>What the bindings of one request encode to, their own sequence's header excluded.</summary>
    /// <param name="bindings">The bindings.</param>
    public static int Size(IReadOnlyList<Varbind> bindings) => bindings.Sum(binding => binding.EncodedLength);

    /// <summary>
    /// How many bindings from <paramref name="start"/> fit <paramref name="budget"/> bytes — at least one while
    /// any remain, because a binding that fits nothing alone is the agent's to accept or refuse.
    /// </summary>
    /// <param name="bindings">The whole request.</param>
    /// <param name="start">The first binding not yet asked.</param>
    /// <param name="budget">The bytes the bindings of one PDU may spend.</param>
    public static int Fitting(IReadOnlyList<Varbind> bindings, int start, int budget)
    {
        int count = 0, spent = 0;
        while (start + count < bindings.Count)
        {
            spent += bindings[start + count].EncodedLength;
            if (spent > budget && count > 0) break;
            count++;
        }
        return count;
    }

    /// <summary>Whether a failure says "ask for less": the agent's <c>tooBig</c>, or this host's refusal to send.</summary>
    /// <param name="failure">What the exchange threw.</param>
    public static bool AsksForLess(SnmpException failure)
        => failure is SnmpMessageSizeException or SnmpErrorException { ErrorStatus: SnmpErrorStatus.TooBig };

    /// <summary>
    /// The GET loop: pack, ask, yield in order; on a refusal, halve and remember.
    /// </summary>
    /// <param name="bindings">Every binding the caller asked for, in order.</param>
    /// <param name="budget">The bytes the bindings of one PDU may spend — asked once, when the first part is packed.</param>
    /// <param name="once">One PDU's exchange; it must throw before its first sample if it is refused.</param>
    /// <param name="refused">Told how many bindings a refused PDU carried, so the channel can log it.</param>
    /// <param name="cancellationToken">Stops the GET between parts and inside one.</param>
    public static async IAsyncEnumerable<SnmpVariableSample> GetAsync(
        IReadOnlyList<Varbind> bindings,
        Func<CancellationToken, ValueTask<int>> budget,
        Func<IReadOnlyList<Varbind>, CancellationToken, IAsyncEnumerable<SnmpVariableSample>> once,
        Action<int> refused,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        int spend = await budget(cancellationToken).ConfigureAwait(false);
        int next = 0;

        // do/while: a GET of nothing is still one (empty) PDU, as it always was — an agent's answer to it is
        // how a caller learns the agent is there.
        do
        {
            int count = Fitting(bindings, next, spend);
            IReadOnlyList<Varbind> part = count == bindings.Count ? bindings : [.. bindings.Skip(next).Take(count)];

            // The refusal arrives on the first MoveNextAsync, before any sample, so it can be caught without a
            // catch around a yield (which C# forbids) and without materialising a part that fits.
            IAsyncEnumerator<SnmpVariableSample> answers = once(part, cancellationToken).GetAsyncEnumerator(cancellationToken);
            bool any;
            try
            {
                any = await answers.MoveNextAsync().ConfigureAwait(false);
            }
            catch (SnmpException failure) when (AsksForLess(failure) && count > 1)
            {
                await answers.DisposeAsync().ConfigureAwait(false);
                refused(count);
                spend = Math.Max(1, Size(part) / 2);       // half of what was refused, and remembered
                continue;                                   // the same objects, fewer per PDU
            }

            try
            {
                while (any)
                {
                    yield return answers.Current;
                    any = await answers.MoveNextAsync().ConfigureAwait(false);
                }
            }
            finally
            {
                await answers.DisposeAsync().ConfigureAwait(false);
            }

            next += count;
        }
        while (next < bindings.Count);
    }
}
