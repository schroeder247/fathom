// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>Context engine discovery</b> (RFC 5343): which engine an agent's management information lives at, read as
/// <c>snmpEngineID.0</c> in a request whose contextEngineID is <c>localEngineID</c> — "the engine that receives this".
/// </summary>
public static class SnmpContextEngineDiscovery
{
    /// <summary>
    /// Discover the agent's context engine ID (RFC 5343 §3.1): a GET of <c>snmpEngineID.0</c> under RFC 5343's
    /// <c>localEngineID</c>. A v3 channel sends it so whatever its authoritative engine; a channel over TLS or DTLS asks
    /// under <c>localEngineID</c> already (<see cref="TsmCodec"/>), and its answer is the engine to name in a
    /// <see cref="TsmCodec"/> from then on, the way a manager talks to an engine behind a proxy.
    /// </summary>
    /// <param name="channel">The channel to the agent.</param>
    /// <param name="cancellationToken">Stops the exchange.</param>
    /// <returns>The engine ID's octets, or <see langword="null"/> when the agent does not serve <c>snmpEngineID</c>.</returns>
    public static async ValueTask<byte[]?> ContextEngineIdAsync(this ISnmpChannel channel, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(channel);
        SnmpValue value;
        if (channel is V3SnmpChannel v3)
        {
            IReadOnlyList<Varbind> reply = await v3.ExecuteAsync(
                PduType.GetRequest, [new Varbind(SnmpEngineGroup.EngineId, SnmpValue.Null)], 0, 0, cancellationToken, TsmCodec.LocalEngineId).ConfigureAwait(false);
            value = reply.Count == 1 ? reply[0].Value : default;
        }
        else
        {
            value = default;
            await foreach (SnmpVariableSample sample in channel.GetAsync([SnmpEngineGroup.EngineId], cancellationToken).ConfigureAwait(false))
                value = sample.Value;
        }

        return value.Type is SmiType.OctetString ? value.AsBytes().ToArray() : null;
    }
}
