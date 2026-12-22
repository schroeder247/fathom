// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using System.Net;
using System.Net.Sockets;
using Fathom.Snmp;
using Xunit;

namespace Fathom.PowerShell.Tests;

/// <summary>
/// <b>An agent that cannot bind is not kept, and never breaks a read of the agents</b> (beta PS-003). A second agent on a
/// port the first holds stayed in the running configuration, every later <c>Get-SnmpAgent</c> threw
/// <c>SocketException</c>, and <c>Save-FathomContext</c> wrote it to the file.
/// </summary>
public sealed class AgentCmdletTests : IDisposable
{
    private readonly Runspace _runspace;
    private readonly string _serves = Path.Combine(Path.GetTempPath(), $"fathom-agent-{Guid.NewGuid():N}.json");

    public AgentCmdletTests()
    {
        File.WriteAllText(_serves, SnmpVariableSet.From(
            [new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1"u8.ToArray()))], SnmpMib.Default).ToJson());
        InitialSessionState state = InitialSessionState.CreateDefault();
        state.ImportPSModule(Path.Combine(Path.GetDirectoryName(typeof(GetSnmpValueCommand).Assembly.Location)!, "Fathom.Snmp.psd1"));
        _runspace = RunspaceFactory.CreateRunspace(state);
        _runspace.Open();
    }

    public void Dispose()
    {
        _runspace.Dispose();
        File.Delete(_serves);
    }

    private (List<PSObject> Output, string[] Errors) Run(string script)
    {
        using var shell = System.Management.Automation.PowerShell.Create();
        shell.Runspace = _runspace;
        shell.AddScript(script);
        List<PSObject> output;
        try
        {
            output = [.. shell.Invoke()];
        }
        catch (RuntimeException terminating)
        {
            return ([], [terminating.Message]);
        }

        return (output, [.. shell.Streams.Error.Select(error => error.ToString())]);
    }

    [Fact]
    public void An_agent_on_a_port_another_holds_is_refused_and_taken_back()
    {
        (_, string[] made) = Run("New-FathomContext | Set-FathomContext; Add-SnmpAgent -Name a -Bind 127.0.0.1:0 -Serves '" + _serves + "' | Out-Null");
        Assert.Empty(made);
        PSObject first = Assert.Single(Run("Get-SnmpAgent -Name a").Output);
        int port = ((IPEndPoint)first.Properties["EndPoint"].Value).Port;

        (_, string[] errors) = Run($"Add-SnmpAgent -Name b -Bind 127.0.0.1:{port} -Serves '{_serves}'");
        (List<PSObject> agents, string[] listed) = Run("Get-SnmpAgent | ForEach-Object -MemberName Name");

        Assert.Contains(errors, error => error.Contains("agent 'b' could not be bound, so the change was taken back", StringComparison.Ordinal));
        Assert.Empty(listed);
        Assert.Equal(["a"], agents.Select(agent => (string)agent.BaseObject));
    }

    [Fact]
    public void An_agent_the_context_holds_but_cannot_bind_is_listed_with_why()
    {
        using var holder = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        holder.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        int taken = ((IPEndPoint)holder.LocalEndPoint!).Port;

        _ = Run($"(New-FathomContext | Set-FathomContext -PassThru).Set(@{{ 'Agents:c:Bind' = '127.0.0.1:{taken}'; 'Agents:c:Serves' = '{_serves}' }})");
        (List<PSObject> agents, string[] errors) = Run("Get-SnmpAgent");

        Assert.Empty(errors);
        PSObject agent = Assert.Single(agents);
        Assert.Null(agent.Properties["EndPoint"].Value);
        Assert.False(string.IsNullOrEmpty((string?)agent.Properties["Refused"].Value));    // the socket's own words, which differ by OS
    }
}
