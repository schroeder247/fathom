// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Mibs;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Testing;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A device describes itself.</b> Its <c>sysObjectID</c> says what it is and its <c>sysORTable</c> says
/// which modules it implements (RFC 3418) — read once, carried on the target, and selectable by a policy:
/// <c>When: Implements("LLDP-MIB")</c> is a fact the device stated, not a label an operator typed.
/// </summary>
public sealed class IdentityTests
{
    internal static SnmpVariableSet Twin(string name, params Oid[] implements)
        => SnmpVariableSet.From(new SnmpV2Mib.SystemGroup { SysDescr = $"{name} running Fathom", SysObjectID = Oid.Parse("1.3.6.1.4.1.8072.3.2.10"), SysName = name, SysUpTime = TimeSpan.FromMinutes(5) })
            .With(SnmpVariableSet.From(implements.Select((id, i) => new SnmpV2Mib.SysOREntry { Index = Oid.Parse((i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)), SysORID = id, SysORDescr = $"module {i + 1}", SysORUpTime = TimeSpan.Zero })));

    private static IConfigurationSection Section(string json)
        => new ConfigurationBuilder().AddJsonStream(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json))).Build().GetSection("Fathom");

    /// <summary>One GET and one walk, and the device has said what it is: the product, the enterprise, the modules by name.</summary>
    [Fact]
    public async Task A_device_says_what_it_is_and_which_modules_it_implements()
    {
        await using ISnmpListener agent = Twin("core-1", IfMib.Module.Identity!.Value, LldpMib.Module.Identity!.Value, Oid.Parse("1.3.6.1.4.1.99999.1")).Serve();
        await using FathomContext context = FathomContext.From(new FathomConfiguration().Environment("lab", lab => lab.Target("core-1", agent.EndPoint.ToString())));
        IFathomTargetNode device = context.Environments["lab"].Targets["core-1"];

        SnmpDeviceIdentity who = await device.IdentifyAsync();

        Assert.Equal(Oid.Parse("1.3.6.1.4.1.8072.3.2.10"), who.ObjectId);
        Assert.Equal(8072u, who.Enterprise);
        Assert.Equal("core-1 running Fathom", who.Description);
        Assert.True(who.Implements("IF-MIB"));
        Assert.True(who.Implements("LLDP-MIB"));
        Assert.False(who.Implements("BGP4-MIB"));
        Assert.Equal(3, who.Capabilities.Length);                                    // the unknown one is listed, not named
        Assert.Null(device.Target.Identity);                                          // asking a device does not recompose the tree; the root does that
    }

    /// <summary>
    /// The root asks every device, composes again with the answers on the targets, and a policy over
    /// <c>Implements</c> selects on them — the device that said LLDP gets the words, its neighbour that did
    /// not keeps its own, and the node that did not change is the same node.
    /// </summary>
    /// <summary>
    /// A target the configuration addresses by host name is identified like any other: the tree reads it through the
    /// channel factory, which resolves the name, so identifying the environment must not ask the unresolved
    /// target for its endpoint first (the CLI's <c>identify --config</c> failed with "endpoint … is unresolved").
    /// </summary>
    [Fact]
    public async Task A_target_addressed_by_host_name_is_identified_with_the_rest()
    {
        await using ISnmpListener agent = Twin("core-1", IfMib.Module.Identity!.Value).Serve();
        await using FathomContext context = FathomContext.From(new FathomConfiguration()
            .Environment("lab", lab => lab.Target("core-1", $"localhost:{agent.EndPoint.Port}")));

        int identified = await context.Environments.IdentifyAsync();

        Assert.Equal(1, identified);
        Assert.True(context.Environments["lab"].Targets["core-1"].Target.Identity?.Implements("IF-MIB"));
    }

    /// <summary>
    /// <b>A dark device costs the rest nothing.</b> The root asks every device at once, through the tree: the one that
    /// answers is identified and composed with its answer, and the one that does not is said once (1021) and composed
    /// as declared.
    /// </summary>
    [Fact]
    public async Task Identifying_the_tree_past_a_dark_device_identifies_the_rest_and_says_which_did_not_answer()
    {
        await using ISnmpListener agent = Twin("core-1", IfMib.Module.Identity!.Value).Serve();
        await using FathomContext context = FathomContext.From(
            new FathomConfiguration().Environment("lab", lab => lab
                .Target("dark-1", "127.0.0.1:9", Dark)
                .Target("core-1", agent.EndPoint.ToString())),
            services => services.AddFakeLogging());
        FakeLogCollector log = context.Services.GetRequiredService<FakeLogCollector>();

        int identified = await context.Environments.IdentifyAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, identified);
        Assert.True(context.Environments["lab"].Targets["core-1"].Target.Implements("IF-MIB"));
        Assert.Null(context.Environments.Identity("lab", "dark-1"));
        FakeLogRecord said = Assert.Single(log.GetSnapshot(), record => record.Id.Id == 1021);
        Assert.Contains("dark-1", said.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// <b>One name in two environments is two devices.</b> Each environment is an address space of its own, so the lab's
    /// <c>core-1</c> and production's are identified apart, each by what it said, though the root asks them in one read.
    /// </summary>
    [Fact]
    public async Task One_name_in_two_environments_is_two_devices_each_identified_by_what_it_said()
    {
        await using ISnmpListener lab = Twin("core-1", IfMib.Module.Identity!.Value).Serve();
        await using ISnmpListener production = Twin("core-1", LldpMib.Module.Identity!.Value).Serve();
        await using FathomContext context = FathomContext.From(new FathomConfiguration()
            .Environment("lab", environment => environment.Target("core-1", lab.EndPoint.ToString()))
            .Environment("production", environment => environment.Target("core-1", production.EndPoint.ToString())));

        Assert.Equal(2, await context.Environments.IdentifyAsync(TestContext.Current.CancellationToken));

        SnmpDeviceIdentity inLab = context.Environments.Identity("lab", "core-1")!;
        SnmpDeviceIdentity inProduction = context.Environments.Identity("production", "core-1")!;
        Assert.True(inLab.Implements("IF-MIB"));
        Assert.False(inLab.Implements("LLDP-MIB"));
        Assert.True(inProduction.Implements("LLDP-MIB"));
        Assert.False(inProduction.Implements("IF-MIB"));
    }

    // A device nothing answers for: the discard port, asked once, briefly.
    internal static void Dark(SnmpTargetOptions target) => _ = target.WithTimeout(TimeSpan.FromMilliseconds(500)).WithRetries(0);

    [Fact]
    public async Task Identifying_the_tree_lets_a_policy_select_on_what_a_device_implements()
    {
        await using ISnmpListener lldp = Twin("core-1", IfMib.Module.Identity!.Value, LldpMib.Module.Identity!.Value).Serve();
        await using ISnmpListener plain = Twin("edge-1", IfMib.Module.Identity!.Value).Serve();
        await using FathomEnvironments root = FathomConfiguration.Build(Section($$"""
            { "Fathom": {
                "Policies": { "lldp-capable": { "When": "Implements(\"LLDP-MIB\")", "Effect": "Modify", "Set": { "Retries": 9 } },
                              "net-snmp": { "When": "Identity != null && Identity.Enterprise == 8072", "Effect": "Append", "Add": { "Tags": { "agent": "net-snmp" } } } },
                "Environments": { "lab": { "Policies": [ "lldp-capable", "net-snmp" ], "Targets": {
                    "core-1": { "Address": "{{lldp.EndPoint}}" },
                    "edge-1": { "Address": "{{plain.EndPoint}}" } } } } } }
            """));
        Assert.All(root.Targets.Select(node => node.Target), target => Assert.Equal(2, target.Retries));          // declared as: nobody has been asked
        IFathomTargetNode edgeBefore = root["lab"].Targets["edge-1"];

        int answered = await root.IdentifyAsync();

        Assert.Equal(2, answered);
        SnmpTarget core = root["lab"].Targets["core-1"].Target;
        SnmpTarget edge = root["lab"].Targets["edge-1"].Target;
        Assert.True(core.Implements("LLDP-MIB"));
        Assert.Equal(9, core.Retries);                                                // the policy selected on what it said
        Assert.False(edge.Implements("LLDP-MIB"));
        Assert.Equal(2, edge.Retries);
        Assert.Equal("net-snmp", core.Tag("agent"));                                  // and on the enterprise it sits under
        Assert.Equal("net-snmp", edge.Tag("agent"));
        Assert.NotSame(edgeBefore, root["lab"].Targets["edge-1"]);               // its identity is new on it: composed afresh
        Assert.Same(root["lab"].Targets["edge-1"], root["lab"].Targets["edge-1"]);
        Assert.NotNull(root.Identity("lab", "core-1"));
    }

    /// <summary>
    /// <b>When the reads happen is the configuration's word.</b> A query never sends them; a policy reads what the
    /// last pass recorded. <c>Identify</c> declared, the host asks every device once at start, and again on the
    /// period it names — the only times <c>sysObjectID</c> and <c>sysORTable</c> go out.
    /// </summary>
    [Fact]
    public async Task The_host_identifies_at_start_when_the_configuration_says_so_and_never_otherwise()
    {
        await using ISnmpListener agent = Twin("core-1", LldpMib.Module.Identity!.Value).Serve();
        await using FathomContext quiet = FathomContext.From(new FathomConfiguration().Environment("lab", lab => lab.Target("core-1", agent.EndPoint.ToString())));
        await quiet.StartAsync();
        await quiet.Environments.GetAsync(["sysName.0"]).ToListAsync();                      // a query ...
        Assert.Null(quiet.Environments.Identity("lab", "core-1"));                             // ... asks nothing about identity

        await using FathomContext told = FathomContext.From(new FathomConfiguration()
            .Environment("lab", lab => lab.Target("core-1", agent.EndPoint.ToString()))
            .WithIdentify());
        Assert.NotNull(told.Options.Identify);
        await told.StartAsync();
        // Wait for the tree to hold the answer, not merely for the answer to be recorded: identification
        // recomposes after every device has replied, so the recorded identity lands before the node does.
        for (int i = 0; i < 1500 && !told.Environments["lab"].Targets["core-1"].Target.Implements("LLDP-MIB"); i++) await Task.Delay(10);

        Assert.True(told.Environments.Identity("lab", "core-1")!.Implements("LLDP-MIB"));
        Assert.True(told.Environments["lab"].Targets["core-1"].Target.Implements("LLDP-MIB"));           // recomposed with the answer on it
    }

    /// <summary>
    /// <b>An Identify section written into a running context starts identification then</b>, as one in the file does at
    /// start: a shell that adds the section in place is answered without starting a new context.
    /// </summary>
    [Fact]
    public async Task An_identify_section_written_in_place_starts_identifying()
    {
        await using ISnmpListener agent = Twin("core-1", LldpMib.Module.Identity!.Value).Serve();
        await using FathomContext context = FathomContext.From(new FathomConfiguration().Environment("lab", lab => lab.Target("core-1", agent.EndPoint.ToString())));
        await context.StartAsync();
        Assert.Null(context.Environments.Identity("lab", "core-1"));

        context.Set("Identify:Hops", 1);
        for (int i = 0; i < 1500 && !context.Environments["lab"].Targets["core-1"].Target.Implements("LLDP-MIB"); i++) await Task.Delay(10);

        Assert.True(context.Environments["lab"].Targets["core-1"].Target.Implements("LLDP-MIB"));
    }
}
