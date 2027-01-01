// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Buffers;
using System.Net;
using Fathom.Snmp;
using Microsoft.Extensions.Logging;

namespace Fathom;

/// <summary>
/// <b>One request message in, its answer out</b>, whatever carried it: a v3 message through the USM engine, a v1 or
/// v2c one through the codec, to the same agent. The UDP listener answers each datagram with it, the TCP listener
/// each framed message (RFC 3430), so the two transports answer alike.
/// </summary>
internal sealed class SnmpRequestAnswerer(ISnmpAgent agent, ISnmpCodec codec, UsmEngine? usm, ILogger? logger, SnmpServerTelemetry telemetry, TimeProvider? clock = null, int? streamLimit = null)
{
    private readonly ISnmpAgent _agent = telemetry.Observe(agent);

    // What anyone can make the agent say is said once a window (beta SEC-005).
    private readonly SnmpLogGate _undecodable = new(1600, clock), _refused = new(1603, clock);

    /// <summary>The encoded answer, or <see langword="null"/> to send nothing.</summary>
    public async ValueTask<ReadOnlyMemory<byte>?> AnswerAsync(ReadOnlyMemory<byte> message, IPEndPoint from, CancellationToken token)
    {
        // A v3 message is not decoded here: its scoped PDU is authenticated and possibly encrypted, so
        // only the engine can open it. Peeking the version is all this may do.
        if (codec.TryPeekVersion(message, out SnmpVersion version) && version is SnmpVersion.V3)
        {
            // The engine's, or nobody's. The version is a field the sender wrote: handed to the community
            // codec, a message that says 3 would reach the agent under whatever its community field
            // spelled, at the security model whose principals an agent takes as already authenticated.
            if (usm is null)
            {
                if (_undecodable.Admit(logger)) logger?.RequestUndecodable(from.ToString(), "an SNMPv3 message, and this listener has no USM engine to open it");
                telemetry.Refused(SnmpServerTelemetry.NoEngine);
                return null;
            }

            // v3: the engine owns the envelope end to end -- it verifies, decrypts, hands the inner
            // PDU to the same agent, and re-encodes under the same credentials.
            UsmEngine.UsmOutcome outcome = await usm.ReceiveAsync(message, _agent, sendersEngines: false, streamLimit ?? SnmpEngineGroup.UdpMaxMessageSize, token).ConfigureAwait(false);

            // Counted in the engine's usmStats AND said here, as the notification receiver says its own
            // (1506): a v3 scan, a wrong passphrase or a skewed clock is otherwise invisible to anyone not
            // polling usmStats. The reason is the counter's name -- never a key, never a passphrase.
            if (outcome.Refusal is { } refusal)
            {
                telemetry.Refused(refusal);
                if (_refused.Admit(logger)) logger?.RequestRefused(from.ToString(), refusal);
            }

            return outcome.Answer;
        }

        SnmpMessage request;
        try
        {
            request = codec.Parse(message);
        }
        catch (Exception failure) when (failure is SnmpException or Fathom.Asn.BerException)
        {
            // One malformed message is one sender's problem, not the end of the agent.
            if (_undecodable.Admit(logger)) logger?.RequestUndecodable(from.ToString(), failure.Message);
            telemetry.Refused(SnmpServerTelemetry.Undecodable);
            return null;
        }

        SnmpMessage? reply = await _agent.HandleAsync(request, Context(request, from), token).ConfigureAwait(false);

        // No reply is an answer: a bad community earns silence, because an error would confirm
        // the port is an agent. Silence on the wire, not in the log: at Debug the agent says it declined.
        if (reply is null)
        {
            logger?.RequestDeclined(request.Pdu.Type, from, request.Pdu.RequestId);
            return null;
        }

        var buffer = new ArrayBufferWriter<byte>();
        codec.Encode(reply, buffer);
        if (buffer.WrittenCount > (streamLimit ?? SnmpRequestContext.RecommendedMaxResponseSize))
        {
            buffer.Clear();
            reply = SnmpResponseBudget.TooBig(reply);
            codec.Encode(reply, buffer);
            if (buffer.WrittenCount > (streamLimit ?? SnmpRequestContext.RecommendedMaxResponseSize)) return null;
        }
        logger?.RequestAnswered(request.Pdu.Type, from, request.Pdu.Varbinds.Count, request.Pdu.RequestId, reply.Pdu.Status);
        return buffer.WrittenMemory;
    }

    /// <summary>
    /// What the agent is told about the asker. v1 and v2c carry a community and nothing else, so the
    /// security name IS the community and the model is the version's community model (RFC 3411 §5: 1 for
    /// SNMPv1, 2 for SNMPv2c). Never 3: that is USM's, and only the engine, having authenticated a message,
    /// says it — whatever version a codec reports for what it parsed.
    /// </summary>
    private SnmpRequestContext Context(SnmpMessage request, IPEndPoint from) => new()
    {
        Source = from,
        SecurityModel = request.Version is SnmpVersion.V1 ? 1 : 2,
        SecurityName = request.Community ?? string.Empty,
        SecurityLevel = SnmpSecurityLevel.NoAuthNoPriv,
        // v1/v2c carry no msgMaxSize, so the budget is RFC 3417 §3's recommended UDP payload. Stated rather
        // than left to the property's default: a responder that silently inherits a bound it never mentions
        // is how A3 came to be -- the value existed and nothing read or wrote it.
        MaxResponseSize = SnmpResponseBudget.Bindings(request, streamLimit ?? SnmpRequestContext.RecommendedMaxResponseSize, codec),
    };
}
