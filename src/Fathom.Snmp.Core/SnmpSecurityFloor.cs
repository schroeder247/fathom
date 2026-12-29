// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>The least security level an agent answers at</b> — net-snmp's <c>rouser operator priv</c>, said once for the
/// agent: a request secured below it is not served. A community request (v1, v2c) is below any level above
/// noAuthNoPriv and earns silence, as a wrong community does; a v3 request below it is answered
/// <c>authorizationError</c>, as RFC 3415 has VACM answer a level it grants nothing at. The configuration says it under
/// an agent as <c>SecurityLevel: AuthPriv</c>.
/// </summary>
/// <remarks>
/// A user is already held to the level it was provisioned at (the USM engine refuses an authPriv user's authNoPriv
/// request); this is the agent's own floor, which also closes the community models on an agent meant for v3 only.
/// </remarks>
public sealed class SnmpSecurityFloor : ISnmpStagingAgent
{
    bool ISnmpStagingAgent.CanStage => _inner is ISnmpStagingAgent { CanStage: true };

    private readonly ISnmpAgent _inner;
    private readonly SnmpSecurityLevel _least;

    /// <summary>The floor over an agent.</summary>
    /// <param name="inner">The agent that answers.</param>
    /// <param name="least">The least level a request must arrive at.</param>
    public SnmpSecurityFloor(ISnmpAgent inner, SnmpSecurityLevel least)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _least = least;
    }

    /// <inheritdoc/>
    public ValueTask<SnmpMessage?> HandleAsync(SnmpMessage request, SnmpRequestContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        if (context.SecurityLevel >= _least) return _inner.HandleAsync(request, context, cancellationToken);
        if (context.SecurityModel is 1 or 2) return ValueTask.FromResult<SnmpMessage?>(null);

        // Only a request earns an answer; anything else below the floor is dropped, as the agent drops it (RFC 3416 §4.2.4).
        return ValueTask.FromResult<SnmpMessage?>(
            request.Pdu.Type is PduType.GetRequest or PduType.GetNextRequest or PduType.GetBulkRequest or PduType.SetRequest
                ? request with
                {
                    Pdu = new Pdu
                    {
                        Type = PduType.Response,
                        RequestId = request.Pdu.RequestId,
                        Status = SnmpErrorStatus.AuthorizationError,
                        ErrorIndex = 0,
                        Varbinds = request.Pdu.Varbinds,
                    },
                }
                : null);
    }
}
