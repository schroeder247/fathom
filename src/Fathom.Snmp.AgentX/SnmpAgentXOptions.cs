// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
namespace Fathom;

/// <summary>
/// <b>AgentX (RFC 2741), as the configuration says it</b> — <c>Fathom:AgentX</c>: this process as the
/// <see cref="Master"/> other processes' subagents register with, and the <see cref="Subagents"/> it runs under another
/// master. Either, both, or neither; <c>AddSnmpAgentX</c> claims the section.
/// </summary>
/// <example>
/// <code language="json">
/// "AgentX": {
///   "Master": { "Agent": "main", "Listen": [ "unix:/var/agentx/master" ] },
///   "Subagents": {
///     "ups": { "Master": "unix:/var/agentx/master", "Serves": "ups.json", "Subtrees": [ "1.3.6.1.2.1.33" ] }
///   }
/// }
/// </code>
/// </example>
[FathomSection("AgentX")]
public sealed class SnmpAgentXOptions
{
    /// <summary>This process as an AgentX master: the agent whose tree subagents extend, and where they connect. No master when unset.</summary>
    public SnmpAgentXMasterOptions? Master { get; set; }

    /// <summary>The subagents this process runs, each serving an agent into a master by name.</summary>
    public IDictionary<string, SnmpAgentXSubagentOptions> Subagents { get; } = new Dictionary<string, SnmpAgentXSubagentOptions>(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// <b>An AgentX master</b>: one of this process's agents, its tree extended by the subtrees subagents register — net-snmp's
/// <c>master agentx</c>. A subagent's subtree is answered with the same access control as the agent's own objects: the
/// agent's communities, write grants and VACM apply to everything it serves.
/// </summary>
public sealed class SnmpAgentXMasterOptions
{
    /// <summary>The agent (a name under <c>Fathom:Agents</c>) whose tree subagents extend; the only agent declared, when unset.</summary>
    public string? Agent { get; set; }

    /// <summary>
    /// Where subagents connect, in net-snmp's <c>agentXSocket</c> words: <c>unix:/var/agentx/master</c> (or the bare
    /// path), <c>tcp:localhost:705</c>, <c>tcp:[::1]:705</c>. Empty, net-snmp's own default: the Unix socket
    /// <c>/var/agentx/master</c>, and loopback TCP port 705 on Windows — so a subagent built for snmpd finds this master
    /// with no configuration of its own. AgentX authenticates no peers, so a master listens only on a Unix socket or
    /// loopback; remote subagents require a mutually authenticated tunnel terminating locally.
    /// </summary>
    public IList<string> Listen { get; } = [];

    /// <summary>
    /// How long a subagent has to answer, when neither its session nor its registration says (RFC 2742
    /// <c>agentxDefaultTimeout</c>, 5 seconds by default). Whole seconds from 1 to 255, as the protocol carries them.
    /// </summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The permissions a Unix socket is created with, in octal: <c>0660</c> by default (owner and group). AgentX
    /// authenticates no one (RFC 2741 §9), so who may open the socket is who may register subtrees — net-snmp's
    /// <c>agentXPerms</c>.
    /// </summary>
    public string SocketPermissions { get; set; } = "0660";

    /// <summary>
    /// How many connections the master holds at once; 64 by default. The connection past it is closed as it arrives
    /// (event 1819). AgentX authenticates no one, so whatever can reach the socket can connect.
    /// </summary>
    public int MaxConnections { get; set; } = 64;

    /// <summary>
    /// How long a connection has to open its first session; 10 seconds by default. A connection that has opened
    /// none by then is closed (event 1819), so a peer that connects and says nothing does not hold a slot.
    /// </summary>
    public TimeSpan OpenTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>How many sessions one connection may hold open; 16 by default. The Open past it is answered <c>openFailed</c>.</summary>
    public int MaxSessionsPerConnection { get; set; } = 16;

    /// <summary>How many registrations one session may hold; 4,096 by default. The Register past it is answered <c>requestDenied</c>.</summary>
    public int MaxRegistrationsPerSession { get; set; } = 4096;

    /// <summary>
    /// Where the notifications subagents send go: target names (<c>Fathom:Targets</c>), each a manager a trap
    /// is sent to — net-snmp's <c>trap2sink</c>. Every notification is also on
    /// <see cref="SnmpAgentXMaster.ReadNotificationsAsync"/> for code to react to, whether or not any are named here.
    /// </summary>
    public IList<string> NotificationTargets { get; } = [];
}

/// <summary>
/// <b>An AgentX subagent</b>: an agent this process serves into another master — snmpd, a vendor's agent, another
/// Fathom — as subtrees of that master's tree. What it serves is a saved variable set (<see cref="Serves"/>) or, in code,
/// any <see cref="ISnmpAgent"/>; it is answered as that agent answers over UDP, and the master's access control decides
/// who reaches it.
/// </summary>
public sealed class SnmpAgentXSubagentOptions
{
    /// <summary>
    /// The local master, in net-snmp's <c>agentXSocket</c> words; net-snmp's default
    /// (<c>unix:/var/agentx/master</c>) when unset. A Unix socket or loopback TCP is required because AgentX defines no
    /// authenticated remote transport.
    /// </summary>
    public string? Master { get; set; }

    /// <summary>The subtrees it registers, by name or OID (<c>upsMIB</c>, <c>1.3.6.1.4.1.99999</c>), each one region of the master's tree.</summary>
    public IList<string> Subtrees { get; } = [];

    /// <summary>
    /// The priority its subtrees are registered at, 1 to 255: the master prefers the lower value between two
    /// registrations of the same subtree (RFC 2741 §7.1.4.1). 127 by default, as the RFC recommends.
    /// </summary>
    public int Priority { get; set; } = 127;

    /// <summary>The context its subtrees are registered in; the default context when unset.</summary>
    public string? Context { get; set; }

    /// <summary>What it serves, as a file: a variable set saved as JSON (<see cref="SnmpVariableSet.ToJson"/>). Code supplies anything richer.</summary>
    public string? Serves { get; set; }

    /// <summary>How it describes itself to the master (<c>o.descr</c>, the AgentX MIB's <c>agentxSessionDescr</c>).</summary>
    public string? Description { get; set; }

    /// <summary>The object that identifies it to the master (<c>o.id</c>), by name or OID; none when unset.</summary>
    public string? ObjectId { get; set; }

    /// <summary>How long the master should wait for its answers (<c>o.timeout</c>), in whole seconds; the master's default when unset.</summary>
    public TimeSpan? Timeout { get; set; }

    /// <summary>
    /// How often it asks the master whether it is still there (an AgentX Ping, RFC 2741 §7.1.11), so a master that went
    /// away is noticed and reconnected to; 15 seconds by default, and never when zero.
    /// </summary>
    public TimeSpan PingInterval { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>
    /// The longest it waits between attempts to reach a master it lost; the wait starts at a second and doubles, with
    /// jitter, up to this. A minute by default.
    /// </summary>
    public TimeSpan MaxReconnectDelay { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>What it serves when code supplies it (<c>AddSnmpAgentXSubagent</c>); a configuration says <see cref="Serves"/>.</summary>
    internal Func<IServiceProvider, ISnmpAgent>? Agent { get; set; }
}
