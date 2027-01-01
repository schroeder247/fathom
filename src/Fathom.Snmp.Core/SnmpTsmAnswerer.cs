// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom.Snmp;
using Microsoft.Extensions.Logging;

namespace Fathom;

/// <summary>
/// <b>One TSM message in, its answer out</b> (RFC 5591): the message is decoded, handed to the agent as security model
/// 4 under the name the transport authenticated, and the response encoded under the request's context and level. TLS
/// answers each framed message with it, and DTLS (the <c>Fathom.Snmp.Dtls</c> package) each record, so the two
/// transports answer alike.
/// </summary>
/// <param name="agent">What answers.</param>
/// <param name="transport">The transport's name, as the log says it.</param>
/// <param name="logger">Where an undecodable message or a faulting agent is said.</param>
/// <param name="telemetry">Where each request is measured.</param>
internal sealed partial class SnmpTsmAnswerer(ISnmpAgent agent, string transport, ILogger logger, SnmpServerTelemetry telemetry)
{
    private readonly ISnmpAgent _agent = telemetry.Observe(agent);

    /// <summary>The encoded answer to <paramref name="message"/> from <paramref name="from"/>, known as <paramref name="name"/>; null to send none.</summary>
    public async ValueTask<ReadOnlyMemory<byte>?> AnswerAsync(ReadOnlyMemory<byte> message, IPEndPoint from, string name, int transportLimit, CancellationToken token)
    {
        V3Message request;
        try
        {
            request = TsmCodec.Decode(message);
        }
        catch (Exception undecodable) when (undecodable is FormatException or Fathom.Asn.BerException or SnmpException)
        {
            Log.Undecodable(logger, transport, from, undecodable.Message);
            telemetry.Refused(SnmpServerTelemetry.Undecodable);
            return null;
        }

        ScopedPdu scoped = request.ScopedPdu!;
        try
        {
            int limit = Math.Min(request.MaxSize, transportLimit);
            var envelope = new V3Message
            {
                MessageId = request.MessageId,
                Reportable = false,
                SecurityLevel = request.SecurityLevel,
                MaxSize = transportLimit,
                ScopedPdu = scoped,
            };
            int budget = SnmpResponseBudget.TsmBindings(envelope, scoped, limit);
            SnmpMessage? reply = await _agent.HandleAsync(
                new SnmpMessage { Version = SnmpVersion.V3, Community = string.Empty, Pdu = scoped.Pdu },
                new SnmpRequestContext
                {
                    Source = from,
                    SecurityModel = TsmCodec.SecurityModel,
                    SecurityName = name,
                    // RFC 5591 §5.2: the level the message asks for, never more than the session gives -- and a
                    // TLS session gives authPriv, so every level a message can ask for is met.
                    SecurityLevel = request.SecurityLevel,
                    ContextEngineId = scoped.ContextEngineId,
                    ContextName = scoped.ContextName,
                    MaxResponseSize = budget,
                    PrincipalVetted = true,
                },
                token).ConfigureAwait(false);
            if (reply is null) return null;

            // RFC 3412 §7.1 step 3: the response carries the request's context and its level back.
            Pdu answer = reply.Pdu.Type is PduType.Report ? reply.Pdu : reply.Pdu with { Type = PduType.Response };
            byte[] encoded = TsmCodec.Encode(envelope with { ScopedPdu = scoped with { Pdu = answer } });
            if (encoded.Length <= limit) return encoded;
            encoded = TsmCodec.Encode(envelope with { ScopedPdu = scoped with { Pdu = SnmpResponseBudget.TooBig(reply).Pdu } });
            if (encoded.Length > limit) return null;
            return encoded;
        }
#pragma warning disable CA1031 // isolation per request, as UdpSnmpListener: an agent may throw anything, and one bad question must not end the session
        catch (Exception failure) when (failure is not OperationCanceledException)
#pragma warning restore CA1031
        {
            Log.Failed(logger, failure, transport, from);
            return null;
        }
    }

    private static partial class Log
    {
        [LoggerMessage(EventId = 1616, Level = LogLevel.Warning, Message = "A message from {Source} over {Transport} could not be decoded as TSM and was dropped: {Reason}")]
        public static partial void Undecodable(ILogger logger, string transport, IPEndPoint source, string reason);

        [LoggerMessage(EventId = 1617, Level = LogLevel.Error, Message = "The agent failed handling a {Transport} request from {Source} and it went unanswered")]
        public static partial void Failed(ILogger logger, Exception failure, string transport, IPEndPoint source);
    }
}
