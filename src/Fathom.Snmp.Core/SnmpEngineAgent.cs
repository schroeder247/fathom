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
/// Supply engine objects to the responder before it applies access control, version and message limits.
/// Explicit instances in the backing store retain precedence.
/// </para>
/// </remarks>
internal sealed class SnmpEngineAgent(ISnmpAgent inner, SnmpEngineIdentity identity, int maxMessageSize) : ISnmpStagingAgent
{
    bool ISnmpStagingAgent.CanStage => inner is ISnmpStagingAgent { CanStage: true };

    /// <inheritdoc/>
    public ValueTask<SnmpMessage?> HandleAsync(SnmpMessage request, SnmpRequestContext context, CancellationToken cancellationToken = default)
        => inner.HandleAsync(request, context with { LocalEngine = identity, EngineMaxSize = maxMessageSize }, cancellationToken);

    private static readonly Oid[] Instances =
        [SnmpEngineGroup.EngineId, SnmpEngineGroup.EngineBoots, SnmpEngineGroup.EngineTime, SnmpEngineGroup.EngineMaxMessageSize];

    // Supplement a read snapshot only. Publishing this revision would expose clock values to SET and other engines.
    internal static SnmpTwin.Revision Include(SnmpTwin.Revision snapshot, Pdu request, SnmpRequestContext context)
    {
        if (context.LocalEngine is not { } engine || request.Type is not (PduType.GetRequest or PduType.GetNextRequest or PduType.GetBulkRequest))
            return snapshot;

        var clock = engine.ReadClock();
        foreach (Oid oid in Instances)
        {
            if (snapshot.Latest.ContainsKey(oid)) continue;
            if (request.Type == PduType.GetRequest && !request.Varbinds.Any(binding => binding.Oid == oid)) continue;
            if (SnmpEngineGroup.TryGetValue(oid, engine, clock, context.EngineMaxSize, out SnmpValue value))
                snapshot = snapshot.Put(oid, new SnmpVariableSample(oid, value, default));
        }
        return snapshot;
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
