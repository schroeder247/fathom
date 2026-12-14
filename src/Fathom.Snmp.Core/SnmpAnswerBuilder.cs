// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>The answer is the budget.</b> A responder's varbind list that knows what it will encode to and refuses
/// the binding that would not fit, so a verb cannot produce a response larger than the requester said it can
/// receive (RFC 3416 §4.2.1, §4.2.3; the size itself is <see cref="SnmpRequestContext.MaxResponseSize"/>).
/// Public because every <see cref="ISnmpAgent"/> owes its requester the same bound: the built-in agent, AgentX's
/// master putting subagents' answers together, and one of your own.
/// </summary>
/// <remarks>
/// <para>
/// The bound is a property of the thing being built, not a check someone remembers to write. GETBULK
/// truncation becomes <c>while (answers.TryAdd(next))</c> and <c>tooBig</c> becomes
/// <see cref="Overflowed"/> — neither verb counts repetitions, because an unbounded repetition count cannot
/// produce an unbounded answer once the list itself is bounded.
/// </para>
/// <para>
/// A <see langword="ref"/> <see langword="struct"/> for the same two reasons <c>BerWriter</c> and
/// <c>BerReader</c> are: a mutable struct copied by value is a defect generator, and this lives for exactly
/// one verb call, so allocating per request is the cost the wire layer exists to avoid.
/// </para>
/// </remarks>
/// <param name="budget">
/// The largest the encoded bindings may become: what is left of the requester's message once everything
/// around them is paid for, which <c>SnmpResponseBudget</c> works out from the request. Sizes come from
/// <c>BerLength</c> through <see cref="Varbind.EncodedLength"/>, so the estimate is the encoder's own
/// arithmetic rather than a second opinion about it.
/// </param>
public ref struct SnmpAnswerBuilder(int budget)
{
    private readonly List<Varbind> _answers = [];
    private int _encoded;

    /// <summary>Whether a binding has been refused for want of room — the condition RFC 3416 §4.2.1 answers with <c>tooBig</c>.</summary>
    public bool Overflowed { get; private set; }

    /// <summary>How many bindings have been accepted.</summary>
    public readonly int Count => _answers.Count;

    /// <summary>
    /// Append <paramref name="binding"/> if it fits, and report whether it did. A caller that stops on
    /// <see langword="false"/> truncates; a caller that carries on and inspects <see cref="Overflowed"/>
    /// reports <c>tooBig</c>. Both are legitimate and the protocol chooses between them per verb.
    /// </summary>
    /// <param name="binding">The binding to append.</param>
    public bool TryAdd(Varbind binding)
    {
        int next = _encoded + binding.EncodedLength;
        if (next > budget)
        {
            Overflowed = true;
            return false;
        }

        _encoded = next;
        _answers.Add(binding);
        return true;
    }

    /// <summary>The bindings accepted so far, in the order they were appended.</summary>
    public readonly IReadOnlyList<Varbind> ToVarbinds() => _answers;
}
