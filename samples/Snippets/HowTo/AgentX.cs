// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom;
using Fathom.Snmp;
using Microsoft.Extensions.DependencyInjection;

namespace Snippets.HowTo;

// docfx/articles/how-to/agentx.md: an agent as an AgentX master, and an agent served into another master as a subagent.
internal static class AgentX
{
    public static void Master(IServiceCollection services, SnmpVariableSet values)
    {
        #region agentx-master
        services.AddSnmpAgent("main", _ => new SnmpAgent(values), agent => agent.Bind = "0.0.0.0:161")
            .RequireCommunity("public")
            .AddAgentXMaster();                         // subagents connect at unix:/var/agentx/master, where snmpd's would
        #endregion
    }

    public static void FromTheFile(IServiceCollection services)
    {
        #region agentx-from-the-file
        services.AddSnmpAgentX();                       // Fathom:AgentX, from the same configuration as the rest of Fathom
        #endregion
    }

    public static void Listen(ISnmpAgentBuilder agent)
    {
        #region agentx-listen
        agent.AddAgentXMaster(master =>
        {
            master.Listen.Add("unix:/run/fathom/agentx");
            master.Listen.Add("tcp:localhost:705");
            master.SocketPermissions = "0660";          // who may open the socket is who may register subtrees
            master.Timeout = TimeSpan.FromSeconds(3);   // agentxDefaultTimeout, when a subagent asks for none
        });
        #endregion
    }

    public static void Sessions(IServiceProvider services)
    {
        #region agentx-sessions
        SnmpAgentXMaster master = services.GetRequiredService<SnmpAgentXMaster>();
        foreach (SnmpAgentXSession session in master.Sessions)
            Console.WriteLine($"session {session.Id} '{session.Description}' ({session.ObjectId}): "
                + $"{master.Registrations.Count(region => region.Session == session.Id)} region(s)");
        #endregion
    }

    public static async Task NotificationsAsync(IServiceProvider services, CancellationToken stopping)
    {
        #region agentx-notifications
        SnmpAgentXMaster master = services.GetRequiredService<SnmpAgentXMaster>();
        await foreach (SnmpNotification trap in master.ReadNotificationsAsync(stopping))
            Console.WriteLine($"{trap.TrapOid} with {trap.Varbinds.Count} binding(s)");
        #endregion
    }

    public static void Subagent(IServiceCollection services, SnmpVariableSet ups)
    {
        #region agentx-subagent
        services.AddSnmpAgentXSubagent("ups", _ => new SnmpAgent(ups), subagent =>
        {
            subagent.Subtrees.Add("1.3.6.1.2.1.33");    // upsMIB; a name the MIB knows works as well
            subagent.Description = "the UPS, through Fathom";
        });
        #endregion
    }

    public static async Task TrapAsync(IServiceProvider services)
    {
        #region agentx-subagent-trap
        SnmpAgentXSubagent ups = services.GetRequiredKeyedService<SnmpAgentXSubagent>("ups");
        bool accepted = await ups.Trap(Oid.Parse("1.3.6.1.2.1.33.2.0.1"))             // upsTrapOnBattery
            .Add(Oid.Parse("1.3.6.1.2.1.33.1.2.3.0"), SnmpValue.Integer(42))           // upsEstimatedMinutesRemaining
            .SendAsync();
        #endregion
        Console.WriteLine(accepted);
    }

    public static async Task ByHandAsync(SnmpVariableSet values)
    {
        #region agentx-by-hand
        using var master = new SnmpAgentXMaster(new SnmpAgentXMasterOptions { Listen = { "tcp:127.0.0.1:705" } });
        await master.StartAsync(CancellationToken.None);
        await using ISnmpListener agent = master.Extend(new SnmpAgent(values)).Serve(new IPEndPoint(IPAddress.Loopback, 161));
        #endregion
        await master.StopAsync(CancellationToken.None);
    }
}
