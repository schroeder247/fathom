// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Net;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Integration.Tests;

/// <summary>
/// <b>The lab's agents, through every face of the SDK.</b> Six real net-snmp agents: read as one
/// environment, found by a sweep, spoken to at v3, walked into a table, probed, polled as a service, and
/// sent traps and informs by net-snmp's own tools. What a served twin cannot prove, a real agent does.
/// </summary>
public sealed class LabTests(ITestOutputHelper output)
{
    private static async Task<bool> UntilAsync(Func<bool> condition, TimeSpan within)
    {
        long started = Stopwatch.GetTimestamp();
        while (Stopwatch.GetElapsedTime(started) < within)
        {
            if (condition()) return true;
            await Task.Delay(100);
        }

        return condition();
    }

    [LabFact]
    public async Task The_six_lab_agents_read_as_one_environment()
    {
        using FathomContext context = FathomContext.From(Lab.Configuration());

        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        await foreach (SnmpVariableSample sample in context.Environments.GetAsync([context.Mib.Reference("sysName.0")]))
            names[sample.Target!] = sample.Value.As<string>();

        foreach ((string target, string name) in names) output.WriteLine($"{target}: {name}");
        Assert.Equal(Lab.Agents.Count, names.Count);
        Assert.Equal(names.Count, names.Values.Distinct(StringComparer.Ordinal).Count());          // six agents, six names
    }

    /// <summary>
    /// The two shapes against real agents, with nothing written per device: the targets are swept out of the
    /// network, a policy over that network supplies the community every one of them wants, and the root's
    /// branches are what they all watch. No row exists to carry either fact, which is the case the second
    /// axis and the union exist for.
    /// </summary>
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
        ISnmpTargetNode anAgent = context.Environments.Targets[Lab.Agents[0]];
        Assert.Equal(Lab.Community, anAgent.Target.Community.Reveal());
        Assert.Equal(1, anAgent.Target.Retries);
        Assert.Equal(["1.3.6.1.2.1.1"], anAgent.Variables.Select(branch => branch.Branch.Oid.ToString()));

        // And they answer, which they would not with the default community the configuration never states.
        Assert.True(
            await UntilAsync(() => context.Status.Answering >= Lab.Agents.Count, TimeSpan.FromSeconds(30)),
            context.Status.ToString());
        output.WriteLine(context.Status.ToString());
        HashSet<string> answering = [.. context.Plane!.Current.Select(sample => sample.Target!)];
        Assert.True(Lab.Agents.All(agent => answering.Contains(agent)), string.Join(", ", answering));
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

        Assert.True(await UntilAsync(() => context.Status.Answering >= Lab.Agents.Count && context.Status.Ticks >= context.Status.Polls, TimeSpan.FromSeconds(30)), context.Status.ToString());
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

    [LabFact]
    public async Task A_v3_agent_answers_an_authPriv_read_and_refuses_the_wrong_passphrase()
    {
        FathomConfiguration configuration = new FathomConfiguration()
            .AddUser(Lab.V3User, AuthProtocol.HmacSha1, Lab.V3Auth, PrivProtocol.Aes128, Lab.V3Priv)
            .AddUser("impostor", AuthProtocol.HmacSha1, "not-the-passphrase", PrivProtocol.Aes128, Lab.V3Priv)
            .Environment("v3", v3 => v3
                .Target("secure", Lab.Agents[0], t => { t.Version = SnmpVersion.V3; t.User = Lab.V3User; })
                .Target("impostor", Lab.Agents[0], t => { t.Version = SnmpVersion.V3; t.User = "impostor"; t.WithChannel(c => { c.Timeout = TimeSpan.FromSeconds(1); c.Retries = 0; }); }));
        using FathomContext context = FathomContext.From(configuration);

        SnmpVariableSet read = await context.Channels.Create(context.Environments.Targets["secure"].Target).ReadAsync(["sysName.0", "sysContact.0"]);
        output.WriteLine($"v3 authPriv: {read.Get<string>("sysName.0")} / {read.Get<string>("sysContact.0")}");
        Assert.NotEmpty(read.Get<string>("sysName.0"));

        await Assert.ThrowsAnyAsync<SnmpException>(async () => await context.Channels.Create(context.Environments.Targets["impostor"].Target).ReadAsync(["sysName.0"]));
    }

    /// <summary>The other protocols a real environment still speaks: MD5 with DES, and SHA-256 with AES, on a net-snmp started beside the lab for exactly this.</summary>
    [LabFact]
    public async Task A_legacy_v3_agent_answers_md5_des_and_sha256_aes()
    {
        FathomConfiguration configuration = new FathomConfiguration()
            .AddUser("legacy", AuthProtocol.HmacMd5, "LegacyAuth2026!", PrivProtocol.Des, "LegacyPriv2026!")
            .AddUser("sha256user", AuthProtocol.HmacSha256, "Sha256Auth2026!", PrivProtocol.Aes128, "Sha256Priv2026!")
            .Environment("legacy", legacy => legacy
                .Target("md5-des", Lab.LegacyAgent, t => { t.Version = SnmpVersion.V3; t.User = "legacy"; t.WithChannel(c => { c.Timeout = TimeSpan.FromSeconds(2); c.Retries = 1; }); })
                .Target("sha256-aes", Lab.LegacyAgent, t => { t.Version = SnmpVersion.V3; t.User = "sha256user"; t.WithChannel(c => { c.Timeout = TimeSpan.FromSeconds(2); c.Retries = 1; }); }));
        using FathomContext context = FathomContext.From(configuration);

        SnmpTargetProbe legacy = await SnmpProbe.ProbeAsync(context.Environments.Targets["md5-des"].Target, context.Channels);
        Assert.SkipWhen(!legacy.Answers && legacy.Error?.Contains("did not answer", StringComparison.Ordinal) == true, $"no legacy agent at {Lab.LegacyAgent}: {legacy.Error}");
        Assert.True(legacy.Answers, legacy.Error);
        Assert.Equal("lab-legacy-md5", legacy.SysName);

        SnmpTargetProbe sha256 = await SnmpProbe.ProbeAsync(context.Environments.Targets["sha256-aes"].Target, context.Channels);
        Assert.True(sha256.Answers, sha256.Error);
        Assert.Equal("lab-legacy-md5", sha256.SysName);
        output.WriteLine($"md5/des {legacy.RoundTrip?.TotalMilliseconds:0}ms, sha256/aes {sha256.RoundTrip?.TotalMilliseconds:0}ms");
    }

    [LabFact]
    public async Task A_walk_of_ifTable_shapes_as_a_table()
    {
        using FathomContext context = FathomContext.From(Lab.Configuration());
        await using ISnmpChannel channel = context.Channels.Create(context.Environments.Targets["agent-01"].Target);

        var walk = new List<SnmpVariableSample>();
        await foreach (SnmpVariableSample sample in channel.WalkAsync(context.Mib.Reference("ifTable"))) walk.Add(sample);
        SnmpTable table = SnmpTable.Shape(context.Mib, "ifTable", walk);

        output.WriteLine($"ifTable: {table.Count} row(s), {walk.Count} cell(s)");
        Assert.True(table.Count >= 1, "a container has at least a loopback interface");
        Assert.All(table, row => Assert.True(row.ContainsKey("ifDescr")));
    }

    [LabFact]
    public async Task A_probe_says_the_agent_answers()
    {
        using FathomContext context = FathomContext.From(Lab.Configuration());

        SnmpTargetProbe probe = await SnmpProbe.ProbeAsync(context.Environments.Targets["agent-02"].Target, context.Channels);

        output.WriteLine(probe.ToString());
        Assert.True(probe.Answers, probe.Error);
        Assert.NotNull(probe.SysName);
        Assert.NotNull(probe.UpTime);
    }

    [LabFact]
    public async Task The_lab_polled_as_a_service_reports_every_agent_answering()
    {
        FathomConfiguration configuration = Lab.Configuration(TimeSpan.FromSeconds(2), stagger: TimeSpan.FromSeconds(1))
            .Watch("system", w => w.WithObjects("sysUpTime.0", "sysName.0"));
        using FathomContext context = FathomContext.From(configuration);
        await context.StartAsync();

        Assert.True(await UntilAsync(() => context.Status.Ticks >= 2 * Lab.Agents.Count, TimeSpan.FromSeconds(20)), context.Status.ToString());
        output.WriteLine(context.Status.ToString());
        Assert.Equal(Lab.Agents.Count, context.Status.Answering);
        Assert.Equal(0, context.Status.Failures);
        Assert.Equal(0, context.Status.Broken);
        await context.StopAsync();
    }

    /// <summary>net-snmp's own <c>snmptrap</c> and <c>snmpinform</c>, from this namespace, into Fathom's receiver: the other implementation's bytes, and its verdict on the acknowledgement.</summary>
    [LabFact]
    public async Task Net_snmp_traps_and_informs_arrive_at_the_receiver_and_the_inform_is_acknowledged()
    {
        await using var receiver = new UdpSnmpNotificationReceiver(new IPEndPoint(IPAddress.Loopback, 0));
        string to = $"127.0.0.1:{receiver.EndPoint.Port}";

        int trap = await RunAsync("snmptrap", $"-v2c -c public {to} '' 1.3.6.1.6.3.1.1.5.3 ifIndex.7 i 7");
        int inform = await RunAsync("snmpinform", $"-v2c -c public -t 2 -r 1 {to} '' 1.3.6.1.6.3.1.1.5.4 ifIndex.7 i 7");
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
