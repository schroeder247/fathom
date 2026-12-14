// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Integration.Tests;

/// <summary>A set of agents the <see cref="AgentContract"/> runs against: the lab, or its in-process twin.</summary>
public interface IAgentEstate
{
    /// <summary>Why the estate cannot be tested here, or <see langword="null"/> when it can.</summary>
    string? Unavailable { get; }

    /// <summary>The agents, as <c>address[:port]</c>, in order (<c>agent-01</c> first).</summary>
    IReadOnlyList<string> Agents { get; }

    /// <summary>The v2c community every agent answers.</summary>
    string Community { get; }

    /// <summary>The v3 user every agent has (SHA, AES).</summary>
    string V3User { get; }

    /// <summary>Its authentication passphrase.</summary>
    string V3Auth { get; }

    /// <summary>Its privacy passphrase.</summary>
    string V3Priv { get; }

    /// <summary>The agent with the legacy users: <c>legacy</c> (MD5, DES) and <c>sha256user</c> (SHA-256, AES); sysName <c>lab-legacy-md5</c>.</summary>
    string LegacyAgent { get; }
}

/// <summary>What every estate composes into.</summary>
public static class AgentEstates
{
    /// <summary>The estate as a configuration: its agents as one scope, v2c, named <c>agent-01</c> onward.</summary>
    public static FathomConfiguration Configuration(this IAgentEstate estate, TimeSpan? interval = null, TimeSpan? stagger = null)
    {
        ArgumentNullException.ThrowIfNull(estate);
        return new FathomConfiguration().Environment("lab", lab =>
        {
            lab.WithInterval(interval ?? TimeSpan.FromSeconds(10)).WithTimeout(TimeSpan.FromSeconds(3)).WithRetries(1);
            if (stagger is { } spread) lab.WithStagger(spread);
            lab.Scope("agents", scope =>
            {
                for (int i = 0; i < estate.Agents.Count; i++) scope.Target($"agent-{i + 1:00}", estate.Agents[i], t => t.WithCommunity(estate.Community));
            });
        });
    }
}

/// <summary>The lab's real net-snmp agents (compose.yaml, profile <c>lab</c>), wherever <see cref="Lab"/> says they are.</summary>
public sealed class LabEstate : IAgentEstate
{
    /// <inheritdoc/>
    public string? Unavailable { get; } = Environment.GetEnvironmentVariable("FATHOM_LAB") != "1"
        ? "the lab is opt-in: tests/Fathom.Snmp.Integration.Tests/lab/test.sh (runs the facts with FATHOM_LAB=1 on the lab's network)"
        : !Lab.IsReachable ? $"the lab agent at {Lab.Agents[0]} does not answer; is the lab up (docker compose --profile lab up -d), and is this process on its network?" : null;

    /// <inheritdoc/>
    public IReadOnlyList<string> Agents => Lab.Agents;

    /// <inheritdoc/>
    public string Community => Lab.Community;

    /// <inheritdoc/>
    public string V3User => Lab.V3User;

    /// <inheritdoc/>
    public string V3Auth => Lab.V3Auth;

    /// <inheritdoc/>
    public string V3Priv => Lab.V3Priv;

    /// <inheritdoc/>
    public string LegacyAgent => Lab.LegacyAgent;
}

/// <summary>
/// <b>The lab, in-process.</b> Six agents and a legacy one on loopback, served by Fathom's own agent and USM engine
/// with the users, protocols, names and interface tables the lab's net-snmp agents have (agent/entrypoint.sh).
/// </summary>
public sealed class TwinEstate : IAgentEstate, IAsyncLifetime
{
    private const string Auth = "ZbxAuth2026!";
    private const string Priv = "ZbxPriv2026!";
    private readonly List<ISnmpListener> _listeners = [];
    private readonly List<string> _agents = [];
    private string _legacy = "";

    /// <inheritdoc/>
    public string? Unavailable => null;

    /// <inheritdoc/>
    public IReadOnlyList<string> Agents => _agents;

    /// <inheritdoc/>
    public string Community => "public";

    /// <inheritdoc/>
    public string V3User => "zbxmon";

    /// <inheritdoc/>
    public string V3Auth => Auth;

    /// <inheritdoc/>
    public string V3Priv => Priv;

    /// <inheritdoc/>
    public string LegacyAgent => _legacy;

    /// <inheritdoc/>
    public ValueTask InitializeAsync()
    {
        string[] names = ["lab-agent-01", "lab-agent-02", "lab-agent-03", "lab-agent-04", "lab-agent-05", "lab-fw-edge-06"];
        foreach (string name in names)
            _agents.Add(Start(name, users => users.AddUser("zbxmon", u => u.WithAuth(AuthProtocol.HmacSha1, Auth).WithPriv(PrivProtocol.Aes128, Priv))));
        _legacy = Start("lab-legacy-md5", users => users
            .AddUser("legacy", u => u.WithAuth(AuthProtocol.HmacMd5, "LegacyAuth2026!").WithPriv(PrivProtocol.Des, "LegacyPriv2026!"))
            .AddUser("sha256user", u => u.WithAuth(AuthProtocol.HmacSha256, "Sha256Auth2026!").WithPriv(PrivProtocol.Aes128, "Sha256Priv2026!")));
        return ValueTask.CompletedTask;
    }

    private string Start(string sysName, Action<UsmUserBuilder> users)
    {
        var engine = new UsmEngine(SnmpEngineIdentity.Create(8072), UsmUsers.Inline(users));
        var listener = new UdpSnmpListener(new SnmpAgent(Device(sysName), Community), new IPEndPoint(IPAddress.Loopback, 0), usm: engine);
        _listeners.Add(listener);
        return listener.EndPoint.ToString();
    }

    // What a net-snmp agent in a container answers for the objects the contract reads: the system group, and an
    // interfaces table with a loopback and an Ethernet row.
    private static SnmpVariableSet Device(string sysName) => SnmpVariableSet.From(
    [
        new Varbind(Oid.Parse("1.3.6.1.2.1.1.1.0"), SnmpValue.OctetString("Linux lab twin"u8.ToArray())),
        new Varbind(Oid.Parse("1.3.6.1.2.1.1.3.0"), SnmpValue.TimeTicks(424_242)),
        new Varbind(Oid.Parse("1.3.6.1.2.1.1.4.0"), SnmpValue.OctetString("lab@fathom.invalid"u8.ToArray())),
        new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString(System.Text.Encoding.ASCII.GetBytes(sysName))),
        new Varbind(Oid.Parse("1.3.6.1.2.1.1.6.0"), SnmpValue.OctetString("fathom lab"u8.ToArray())),
        new Varbind(Oid.Parse("1.3.6.1.2.1.2.1.0"), SnmpValue.Integer(2)),
        new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.1.1"), SnmpValue.Integer(1)),
        new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.1.2"), SnmpValue.Integer(2)),
        new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.2.1"), SnmpValue.OctetString("lo"u8.ToArray())),
        new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.2.2"), SnmpValue.OctetString("eth0"u8.ToArray())),
        new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.4.1"), SnmpValue.Integer(65536)),
        new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.4.2"), SnmpValue.Integer(1500)),
        new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.8.1"), SnmpValue.Integer(1)),
        new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.8.2"), SnmpValue.Integer(1)),
        new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.10.1"), SnmpValue.Counter32(120_000)),
        new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.10.2"), SnmpValue.Counter32(987_654)),
    ], SnmpMib.Default);

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        foreach (ISnmpListener listener in _listeners) await listener.DisposeAsync();
    }
}
