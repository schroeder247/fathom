// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Net;

namespace Fathom.Snmp;

/// <summary>What a manager requires of the PDU it gets back, and how it writes the one it sends.</summary>
public static class PduExtensions
{
    /// <summary>
    /// The read form of a list of objects: one <see cref="Varbind"/> per OID carrying
    /// <see cref="SnmpValue.Null"/>, which is what RFC 3416 §4.2.1 puts in a GET/GETNEXT/GETBULK request.
    /// One implementation, because it was written out three times identically — in the v1/v2c channel, the
    /// v3 channel, and the handler channel — and three copies of a loop is three places for it to drift.
    /// </summary>
    /// <param name="oids">The objects to read.</param>
    public static Varbind[] ToNullBindings(this IReadOnlyList<Oid> oids)
    {
        ArgumentNullException.ThrowIfNull(oids);
        var bindings = new Varbind[oids.Count];
        for (int i = 0; i < oids.Count; i++) bindings[i] = new Varbind(oids[i], SnmpValue.Null);
        return bindings;
    }

    /// <summary>
    /// Require that this response PDU answers the request it is a response to — RFC 3416 §4.2.1 and §4.2.5:
    /// a GET or SET response carries a variable binding for <b>each</b> binding of the request, in the same
    /// order. GETNEXT and GETBULK are exempt by definition, since their answers are successors.
    /// </summary>
    /// <remarks>
    /// An extension on <see cref="Pdu"/> because that is what the rule is about, and because both channels
    /// need it — it lived as a static on the v1/v2c channel that the v3 channel reached across for, which
    /// put a fact about responses inside one implementation of one of them.
    /// <para>
    /// Checked at all because the failure is otherwise silent: nothing downstream can tell that
    /// <c>result[0]</c> is not the object the caller asked for.
    /// </para>
    /// </remarks>
    /// <param name="response">The response PDU.</param>
    /// <param name="type">The operation that was sent.</param>
    /// <param name="request">The bindings that were sent.</param>
    /// <param name="from">The peer, named in the message.</param>
    public static void RequireAnswers(this Pdu response, PduType type, IReadOnlyList<Varbind> request, IPEndPoint from)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentNullException.ThrowIfNull(request);
        if (type is not (PduType.GetRequest or PduType.SetRequest)) return;

        IReadOnlyList<Varbind> answered = response.Varbinds;
        if (answered.Count != request.Count)
            throw new SnmpProtocolException(
                $"{from} answered a {type} for {request.Count} object(s) with {answered.Count} variable binding(s); " +
                $"RFC 3416 requires one for each, in order (first asked: {(request.Count > 0 ? request[0].Oid.ToString() : "none")})");

        for (int i = 0; i < request.Count; i++)
            if (!answered[i].Oid.Equals(request[i].Oid))
                throw new SnmpProtocolException(
                    $"{from} answered a {type} out of correspondence: binding {i + 1} asked for {request[i].Oid} " +
                    $"and came back as {answered[i].Oid}. Reading it positionally would report one object's value as another's");
    }
}
