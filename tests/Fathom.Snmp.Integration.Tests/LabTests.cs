// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Net;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Integration.Tests;

/// <summary>
/// <b>What only the real network can say.</b> A sweep of the lab's subnet finding exactly its agents, a policy
/// reaching every swept agent, and net-snmp's own <c>snmptrap</c> and <c>snmpinform</c> bytes arriving at
/// Fathom's receiver. What the SDK does with an agent is the <see cref="AgentContract"/>, run against the twins
/// in the gate and against these same agents nightly.
/// </summary>
public sealed class LabTests(ITestOutputHelper output)
{
    [LabFact]
    public async Task A_policy_and_the_root_branches_reach_every_swept_agent()
    {
        FathomConfiguration configuration = new FathomConfiguration()
            .Environment("lab", lab => lab
                .WithInterval(TimeSpan.FromSeconds(3)).WithTimeout(TimeSpan.FromSeconds(1)).WithRetries(0)
                .Variable("system")                                                        // what every agent watches
                .Scope("net", scope => scope.Discover(Lab.Network)))                       // the Discover block names no community
            .Policy("lab-net", p => p.Where($"In(\"{Lab.Network}\")").Modify(set => { set.Community = Lab.Community; set.Retries = 1; }))
            .Watch("names", w => w.WithObjects("sysName.0"));
        using FathomContext context = FathomContext.From(configuration);
        await context.StartAsync();

        // Every swept target took the policy's community and retries, and the root's one branch.
        IFathomTargetNode anAgent = context.Environments.Targets[Lab.Agents[0]];
        Assert.Equal(Lab.Community, anAgent.Target.Community.Reveal());
        Assert.Equal(1, anAgent.Target.Retries);
        Assert.Equal(["1.3.6.1.2.1.1"], anAgent.Variables.Select(branch => branch.Branch.Oid.ToString()));

        // And they answer, which they would not with the default community the configuration never states. Waited for
        // as asserted, agent by agent: the sweep also finds the legacy agent, so a count of six was reached once with
        // one of these still to answer.
        Assert.True(
            await Eventually.TrueAsync(() => Lab.Agents.All(agent => context.Plane!.Current.Any(sample => sample.Target == agent))),
            $"{context.Status}; answering: {string.Join(", ", context.Plane!.Current.Select(sample => sample.Target).Distinct())}");
        output.WriteLine(context.Status.ToString());
        await context.StopAsync();
    }

    [LabFact]
    public async Task A_sweep_of_the_lab_network_finds_exactly_the_agents()
    {
        FathomConfiguration configuration = new FathomConfiguration()
            .Environment("sweep", sweep => sweep.WithInterval(TimeSpan.FromSeconds(3)).WithTimeout(TimeSpan.FromSeconds(1)).WithRetries(0)
                .Scope("net", scope => scope.Discover(Lab.Network, d => d.Community = Lab.Community)))
            .Watch("names", w => w.WithObjects("sysName.0"));
        using FathomContext context = FathomContext.From(configuration);
        await context.StartAsync();

        Assert.True(await Eventually.TrueAsync(() => context.Status.Answering >= Lab.Agents.Count && context.Status.Ticks >= context.Status.Polls), context.Status.ToString());
        output.WriteLine(context.Status.ToString());
        HashSet<string> answering = [.. context.Plane!.Current.Select(sample => sample.Target!)];
        // The six that exist answered (and so did anything else started in the network for other facts, such as
        // the legacy agent); every other address in the sweep was asked and stayed silent.
        Assert.True(Lab.Agents.All(agent => answering.Contains(agent)), string.Join(", ", answering));
        Assert.Equal(answering.Count, context.Status.Answering);
        Assert.True(context.Status.Polls > context.Status.Answering, "a sweep asks every address in the network");
        Assert.Equal(context.Status.Polls - context.Status.Answering, context.Status.Failures);
        await context.StopAsync();
    }

    /// <summary>net-snmp's own <c>snmptrap</c> and <c>snmpinform</c>, from this namespace, into Fathom's receiver: the other implementation's bytes, and its verdict on the acknowledgement.</summary>
    [LabFact]
    public async Task Net_snmp_traps_and_informs_arrive_at_the_receiver_and_the_inform_is_acknowledged()
    {
        await using var receiver = new UdpSnmpNotificationReceiver(new IPEndPoint(IPAddress.Loopback, 0));
        string to = $"127.0.0.1:{receiver.EndPoint.Port}";

        // Numeric OIDs: a distribution's net-snmp tools often ship without the MIBs (Debian's do), and ifIndex.7 is a name only a MIB resolves.
        int trap = await RunAsync("snmptrap", $"-v2c -c public {to} '' 1.3.6.1.6.3.1.1.5.3 1.3.6.1.2.1.2.2.1.1.7 i 7");
        int inform = await RunAsync("snmpinform", $"-v2c -c public -t 2 -r 1 {to} '' 1.3.6.1.6.3.1.1.5.4 1.3.6.1.2.1.2.2.1.1.7 i 7");
        Assert.Equal(0, trap);
        Assert.Equal(0, inform);                                                                 // net-snmp exits non-zero when an inform is never acknowledged

        var kinds = new List<PduType>();
        using var give_up = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await foreach (SnmpNotification notification in receiver.WithCancellation(give_up.Token))
        {
            kinds.Add(notification.Kind);
            output.WriteLine($"{notification.Kind} {notification.TrapOid} from {notification.Source}");
            if (kinds.Count == 2) break;
        }

        Assert.Contains(PduType.TrapV2, kinds);
        Assert.Contains(PduType.InformRequest, kinds);
    }

    private static async Task<int> RunAsync(string tool, string arguments)
    {
        using var process = Process.Start(new ProcessStartInfo("/bin/sh", $"-c \"{tool} {arguments}\"") { RedirectStandardError = true, RedirectStandardOutput = true })!;
        await process.WaitForExitAsync();
        return process.ExitCode;
    }
}
