// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;

using Fathom.Snmp;

namespace Fathom;


/// <summary>
/// The request's security and dispatch facts — RFC 3412's <c>processPdu</c> tuple, minus ceremony: <b>who</b>
/// is asking (the principal), under which <b>model</b> and <b>level</b>, against which <b>context</b>, and how
/// large the response may be. The message-processing tier (listener for v1/v2c, the USM engine for v3)
/// establishes it; the agent and its decorators (VACM keys access on model + principal) consume it.
/// </summary>
public sealed record SnmpRequestContext
{
    /// <summary>
    /// When present, validate a SET without publishing changes. On success pass exactly one prepared transaction
    /// to this callback before returning the response. The coordinator owns the transaction from that point.
    /// Ordinary requests leave this unset. Decorators must preserve it when forwarding the context.
    /// </summary>
    public Action<ISnmpSetTransaction>? PrepareSet { get; init; }

    /// <summary>The scoped PDU's context engine ID, empty for a community request.</summary>
    public ReadOnlyMemory<byte> ContextEngineId { get; init; }

    internal SnmpEngineIdentity? LocalEngine { get; init; }
    internal int EngineMaxSize { get; init; } = SnmpEngineGroup.UdpMaxMessageSize;

    /// <summary>The security model: 1 = v1 community, 2 = v2c community, 3 = USM, 4 = TSM.</summary>
    public required int SecurityModel { get; init; }
    /// <summary>The principal: the community string (v1/v2c) or the USM user name (v3).</summary>
    public required string SecurityName { get; init; }
    /// <summary>The level the request was actually secured at.</summary>
    public SnmpSecurityLevel SecurityLevel { get; init; }
    /// <summary>The context name from the scoped PDU (v3), or the empty default context (v1/v2c).</summary>
    public string ContextName { get; init; } = string.Empty;

    /// <summary>Where the request came from; <see langword="null"/> when the transport did not say.</summary>
    public System.Net.IPEndPoint? Source { get; init; }
    /// <summary>
    /// The largest datagram RFC 3417 §3 recommends a UDP responder assume when the request does not say —
    /// v1 and v2c carry no <c>msgMaxSize</c>, so this is the message size their answers are held to. Stated
    /// once, here, because a responder and its transport disagreeing about the bound is not a bound.
    /// </summary>
    public const int RecommendedMaxResponseSize = 1472;

    /// <summary>
    /// What the variable bindings of the response may encode to — the sum of their
    /// <see cref="Varbind.EncodedLength"/> — for the whole message to be one the requester can receive.
    /// </summary>
    /// <remarks>
    /// RFC 3412's <c>maxSizeResponseScopedPDU</c>, taken down to the bindings by the tier that will wrap the
    /// answer: the largest message the requester accepts (its v3 <c>msgMaxSize</c>;
    /// <see cref="RecommendedMaxResponseSize"/> for v1 and v2c over UDP) or this host can send, whichever is
    /// smaller, less the header, the security parameters and the PDU's own fields at the request's version and
    /// security level. A responder that keeps its bindings within it has kept its message within the
    /// requester's maximum (RFC 3416 §4.2.1, §4.2.3). A context made by hand, with no message to measure,
    /// starts from the whole of <see cref="RecommendedMaxResponseSize"/>.
    /// </remarks>
    public int MaxResponseSize { get; init; } = RecommendedMaxResponseSize;

    /// <summary>
    /// The caller's resolved read view, or <see langword="null"/> for everything-visible. RFC 3415 places access
    /// control <i>inside</i> the management operation: a GETNEXT/GETBULK traversal must <b>skip</b> objects
    /// outside the view and continue to the next accessible one — masking after the fact would terminate walks
    /// at the first excluded subtree. An access-control decorator (VACM) narrows the context with this predicate;
    /// the responder's successor function honors it.
    /// </summary>
    public Func<Oid, bool>? ReadView { get; init; }

    /// <summary>
    /// The caller's resolved write view, when an access-control layer above (VACM) granted one — RFC 3415's
    /// <c>vacmAccessWriteViewName</c>, resolved. <see langword="null"/> means <b>no layer granted writes</b>, not
    /// "everything is writable": the responder then grants a SET only on its own words (an
    /// <c>SnmpAgent</c>'s write community), so a principal vetted for reading is never thereby allowed to write.
    /// </summary>
    public Func<Oid, bool>? WriteView { get; init; }

    /// <summary>
    /// Whether an upstream component has already vetted <see cref="SecurityName"/> against its own principal
    /// table, so a responder below it must not re-check the principal against a narrower list of its own.
    /// <para>
    /// v3 has always worked this way — USM vets the principal before the request reaches a responder, which is
    /// why a responder skips its community check for security model 3. RFC 3415's com2sec mapping is the same
    /// arrangement for the community models: VACM maps <b>many</b> communities to groups, and a single-community
    /// gate underneath would discard every principal but one, making the mapping unreachable. A component that
    /// sets this has accepted the principal; one that has not mapped it drops the request instead
    /// (<c>VacmAgent</c> does exactly that), so this widens nothing on its own.
    /// </para>
    /// </summary>
    public bool PrincipalVetted { get; init; }

    /// <summary>
    /// How the USM engine the request came through changes the requester's own keys (RFC 3414 §5), when it serves
    /// that: handed the SET, it answers it. The engine does not apply a key change itself; it lends this to the
    /// responder, so the SET passes every layer a SET passes (the security floor, VACM, the write grants) and is
    /// applied only by a responder that found the requester may write those instances.
    /// </summary>
    internal Func<Pdu, Pdu>? UsmKeyChange { get; init; }
}

/// <summary>
/// The server-side handler — the "app" of an SNMP agent, the mirror of <see cref="ISnmpChannel"/> on the
/// client. Given a decoded request message and its <see cref="SnmpRequestContext"/> it returns the response
/// message, or <see langword="null"/> to drop it (answer nothing, as a real agent does for a bad community).
/// Implement this to serve your own state; the built-in <c>SnmpAgent</c> serves a <c>SnmpVariableSet</c>. A listener
/// hosts it and owns the wire.
/// </summary>
public interface ISnmpAgent
{
    /// <summary>Handle a decoded request; return the response, or <see langword="null"/> to send nothing.</summary>
    /// <param name="request">The decoded request message.</param>
    /// <param name="context">The request's security and dispatch facts (principal, model, level, context, size budget).</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    ValueTask<SnmpMessage?> HandleAsync(SnmpMessage request, SnmpRequestContext context, CancellationToken cancellationToken = default);
}

/// <summary>
/// <b>What a bound agent serves, extended by a part of Fathom beyond the core.</b> The agent host applies every one the
/// container holds, in registration order, to what an agent serves — what <c>AddSnmpAgent</c> supplied, or the set its
/// <c>Serves</c> file holds — <i>before</i> any decorator, so the access control the decorators and the configuration
/// add (VACM, communities, write grants) covers what an extension adds as much as what the agent served to begin with.
/// </summary>
/// <remarks>
/// HttpClientFactory's <c>IHttpMessageHandlerBuilderFilter</c> is the precedent: a component registered once in the
/// container shapes every named client it applies to, whichever order the application's own registrations ran in.
/// A decorator shapes how an agent answers; an extension changes what it serves — AgentX's master, whose subagents'
/// subtrees become part of the agent's tree, is one.
/// </remarks>
public interface ISnmpAgentExtension
{
    /// <summary>The agent named <paramref name="name"/>, extended; <paramref name="served"/> itself when this extension does not apply to it.</summary>
    /// <param name="name">The agent's name, as its configuration declares it.</param>
    /// <param name="served">What it serves, before any decorator.</param>
    ISnmpAgent Extend(string name, ISnmpAgent served);
}

/// <summary>Hosts an <see cref="ISnmpAgent"/> on a transport — the server-side substrate, the mirror of <c>ISnmpExchange</c>.</summary>
/// <remarks>
/// <b>Threads and ownership.</b> A listener answers requests concurrently, so the agent it hosts is called from several
/// threads at once. A listener you started is yours to dispose, which closes its socket; one a container injected by
/// name is the container's, follows the configuration, and is not closed by disposing it.
/// </remarks>
public interface ISnmpListener : IDisposable, IAsyncDisposable
{
    /// <summary>The bound endpoint (with the resolved port).</summary>
    IPEndPoint EndPoint { get; }

    /// <summary>
    /// The target a manager reaches this listener by: its <see cref="EndPoint"/>, named for it, and
    /// <see cref="SnmpTarget"/>'s defaults for the rest. A target is a record, so another community, name or
    /// version is <c>listener.Target with { Community = "private" }</c>, never a target rebuilt from the endpoint.
    /// </summary>
    SnmpTarget Target => new() { EndPoint = EndPoint };
}

/// <summary>
/// An agent that can prepare SET requests for a coordinator such as an AgentX master. An ordinary
/// <see cref="ISnmpAgent"/> may publish a write immediately, so the coordinator checks this capability first.
/// </summary>
public interface ISnmpStagingAgent : ISnmpAgent
{
    /// <summary>Whether this agent and the complete chain it delegates to honor <see cref="SnmpRequestContext.PrepareSet"/>.</summary>
    bool CanStage { get; }
}

/// <summary>
/// One prepared SET. Dispose releases resources and discards any uncommitted changes. After a successful
/// commit, only an explicit undo reverses it. Each transaction belongs to a single coordinator.
/// </summary>
public interface ISnmpSetTransaction : IAsyncDisposable
{
    /// <summary>Publish the prepared changes together. Return false on a conflict or other commit failure.</summary>
    /// <param name="cancellationToken">Cancels the operation.</param>
    ValueTask<bool> CommitAsync(CancellationToken cancellationToken = default);

    /// <summary>Undo the commit, or succeed if nothing was published. Return false if restoration failed.</summary>
    /// <param name="cancellationToken">Cancels the operation.</param>
    ValueTask<bool> UndoAsync(CancellationToken cancellationToken = default);
}
