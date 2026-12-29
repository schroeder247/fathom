// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>An agent that knows which engine it is</b>: a GET of the snmpEngine group (RFC 3411 §5) that the agent beneath
/// has no answer for is answered from the engine's identity — what RFC 5343's context engine discovery reads.
/// </summary>
/// <remarks>
/// <para>
/// A USM engine (<see cref="UsmEngine"/>) answers the group itself, since its identity is already its own; this
/// decorator is for an agent served under another security model, where nothing below the agent knows the engine:
/// TLS or DTLS under the Transport Security Model, whose manager has no USM discovery and asks with RFC 5343's
/// <c>localEngineID</c> instead (<see cref="TsmCodec"/> does by default).
/// </para>
/// <para>
/// The group is answered past any access control above the agent: an engine's ID, boots and time travel in the header
/// of every USM message it sends, discovery Reports included, so reading them says nothing new. An object the agent
/// beneath does answer is left as it answered.
/// </para>
/// </remarks>
internal sealed class SnmpEngineAgent(ISnmpAgent inner, SnmpEngineIdentity identity, int maxMessageSize) : ISnmpStagingAgent
{
    bool ISnmpStagingAgent.CanStage => inner is ISnmpStagingAgent { CanStage: true };

    /// <inheritdoc/>
    public async ValueTask<SnmpMessage?> HandleAsync(SnmpMessage request, SnmpRequestContext context, CancellationToken cancellationToken = default)
    {
        SnmpMessage? response = await inner.HandleAsync(request, context, cancellationToken).ConfigureAwait(false);
        return response is null ? null : response with { Pdu = Answered(request.Pdu, response.Pdu, identity, maxMessageSize) };
    }

    /// <summary>
    /// <paramref name="response"/> with each snmpEngine instance a GET in <paramref name="request"/> found no object
    /// for answered from <paramref name="identity"/>; the response itself when there is none.
    /// </summary>
    internal static Pdu Answered(Pdu request, Pdu response, SnmpEngineIdentity identity, int maxMessageSize)
    {
        if (request.Type is not PduType.GetRequest || response.Status is not SnmpErrorStatus.NoError
            || response.Varbinds.Count != request.Varbinds.Count)
            return response;

        Varbind[]? filled = null;
        for (int i = 0; i < response.Varbinds.Count; i++)
        {
            Varbind binding = response.Varbinds[i];
            if (binding.Value.Type is not (SmiType.NoSuchObject or SmiType.NoSuchInstance)
                || !SnmpEngineGroup.TryGetValue(binding.Oid, identity, maxMessageSize, out SnmpValue value))
                continue;
            filled ??= [.. response.Varbinds];
            filled[i] = new Varbind(binding.Oid, value);
        }

        return filled is null ? response : response with { Varbinds = filled };
    }
}

/// <summary>The fluent verb for answering the snmpEngine group — every other agent decorator chains, so this one does too.</summary>
public static class SnmpEngineAgentExtensions
{
    /// <summary>
    /// Answer the snmpEngine group (RFC 3411 §5) from <paramref name="identity"/> where this agent has no answer, so a
    /// manager can discover the engine by RFC 5343: <c>new SnmpAgent(data).WithEngine(identity)</c> under a TLS or DTLS
    /// listener. A <see cref="UsmEngine"/> answers the group itself.
    /// </summary>
    /// <param name="agent">The agent to extend.</param>
    /// <param name="identity">The engine's ID, boots and clock.</param>
    /// <param name="maxMessageSize">snmpEngineMaxMessageSize: the largest message the engine's transport carries; a UDP datagram's by default.</param>
    public static ISnmpAgent WithEngine(this ISnmpAgent agent, SnmpEngineIdentity identity, int maxMessageSize = SnmpEngineGroup.UdpMaxMessageSize)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxMessageSize, 484);   // RFC 3411's maxSize floor
        return new SnmpEngineAgent(agent, identity, maxMessageSize);
    }
}
