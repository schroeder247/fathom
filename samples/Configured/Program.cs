// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

// The devices the configuration addresses, served in this process. vault-1 (v3) is deliberately not served:
// the configuration composes it, and the recipes read only what answers.
await using ISnmpListener core1 = Serve("core-1", 18161, interfaces: 2);
await using ISnmpListener core2 = Serve("core-2", 18162, interfaces: 3);
await using ISnmpListener edge1 = Serve("edge-1", 18163, interfaces: 1);
await using ISnmpListener stray1 = Serve("stray-1", 18164, interfaces: 1);

// The configuration is copied so the reload step can edit it without touching the source tree.
string file = Path.Combine(AppContext.BaseDirectory, "environment.live.yaml");
File.Copy(Path.Combine(AppContext.BaseDirectory, "environment.yaml"), file, overwrite: true);

Layer("1. The configuration");
await foreach (string line in File.ReadLinesAsync(file).Where(l => l.Length > 0 && !l.TrimStart().StartsWith('#')).Take(24))
    Print(line);
Print("...");

Layer("2. IConfiguration: the YAML became the flat Section:Key map every provider speaks (reload on change)");
IConfiguration configuration = new ConfigurationBuilder()
    .SetBasePath(AppContext.BaseDirectory)
    .AddYamlFile(Path.GetFileName(file), optional: false, reloadOnChange: true)
    .Build();
IConfigurationSection fathom = configuration.GetSection("Fathom");
foreach ((string key, string? value) in fathom.AsEnumerable(makePathsRelative: true).Where(p => p.Value is not null).OrderBy(p => p.Key, StringComparer.Ordinal).Take(28))
    Print($"{key} = {(key.Contains("Password", StringComparison.Ordinal) ? "********" : value)}");
Print($"... {fathom.AsEnumerable(makePathsRelative: true).Count(p => p.Value is not null)} keys in all");

Layer("3. The options graph: Bind validates the whole configuration before anything starts");
FathomConfiguration options = FathomConfiguration.Bind(fathom);
FathomEnvironmentOptions lab = options.Environments["lab"];
Print($"environment 'lab': Interval={lab.Interval} Timeout={lab.Timeout} Retries={lab.Retries} Stagger={lab.Stagger}");
foreach (FathomConfigurationSection section in FathomConfigurationSections.InOrder)          // generated from [OptionsSection], in composition order
{
    string key = FathomConfigurationSections.Key(section);
    string shape = section switch
    {
        FathomConfigurationSection.Security => $"{options.Security?.Users.Count ?? 0} user(s): {string.Join(", ", options.Security?.Users.Select(u => $"{u.Name} ({u.Auth}/{u.Priv})") ?? [])}",
        FathomConfigurationSection.Mibs => $"{options.Mibs?.Directories.Count ?? 0} director(ies), {options.Mibs?.Modules.Count ?? 0} module(s)",
        FathomConfigurationSection.Policies => $"{options.Policies.Count}: {string.Join(", ", options.Policies.Select(p => $"{p.Key} ({p.Value.Effect})"))}",
        FathomConfigurationSection.Environments => $"{options.Environments.Count}: {string.Join(", ", options.Environments.Select(e => $"{e.Key} ({e.Value.Scopes.Count} scope(s))"))}",
        FathomConfigurationSection.Channels => $"{options.Channels.Count}: {string.Join(", ", options.Channels.Keys)}",
        FathomConfigurationSection.Receivers => $"{options.Receivers.Count}: {string.Join(", ", options.Receivers.Select(r => $"{r.Key} @ {r.Value.Bind}, buffer {r.Value.Buffer} {r.Value.WhenFull}"))}",
        FathomConfigurationSection.Agents => $"{options.Agents.Count}: {string.Join(", ", options.Agents.Select(a => $"{a.Key} @ {a.Value.Bind}"))}",
        FathomConfigurationSection.Watches => $"{options.Watches.Count}: {string.Join(", ", options.Watches.Select(w => $"{w.Key} ({w.Value.Objects.Count} object(s) every {w.Value.Interval})"))}",
        _ => "?",
    };
    Print($"{key,-10} ({FathomConfigurationSections.OptionsType(section).Name,-26}) {shape}");
}

Layer("4. A typo stops the deployment, with the path to it");
try
{
    FathomConfiguration.Bind(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["Scopes:east:Targets:0:Address"] = "not an address at all",
        ["Scopes:east:Targets:0:Variables:0:Interval"] = "00:00:05",   // and no OidPrefix
    }).Build());
}
catch (InvalidOperationException invalid)
{
    foreach (string line in invalid.Message.Split('\n')) Print(line);
}

Layer("5. The host is the context: its own configuration is the configuration, AddFathom() binds it, and what the configuration declares starts with the host");
HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
builder.Configuration.SetBasePath(AppContext.BaseDirectory).AddYamlFile(Path.GetFileName(file), optional: false, reloadOnChange: true);   // watched: a save reaches the tree
// Secrets as files: a directory where each file is one key, the way Docker and Kubernetes mount secrets and
// systemd's LoadCredential drops credentials -- here the operator community for vault-1, overriding the YAML.
string secrets = Directory.CreateTempSubdirectory("fathom-secrets-").FullName;
await File.WriteAllTextAsync(Path.Combine(secrets, "Fathom__Channels__lab-core-1__Community"), "public");   // the YAML holds a placeholder the device refuses
builder.Configuration.AddKeyPerFile(secrets, optional: false);
builder.Services
    .AddFathom()                                                                        // the host's Fathom section, followed as the host reloads it
    .AddSnmpAgent("sim", _ => new SnmpAgent(SimulatedDevice("sim-1"), community: "public"));   // live state is supplied in code; a saved capture would be Agents:sim:Serves
// Redaction: what the SDK marks [Secret] -- communities, passphrases -- is classified data. AddFathom registered
// the erasing redactor for that classification; the host decides whether its log pipeline redacts at all.
builder.Logging.EnableRedaction();
using IHost host = builder.Build();
await host.StartAsync();                                                              // the tree, the plane, the agents, the receivers
IServiceProvider services = host.Services;

FathomEnvironments environment = services.GetRequiredService<FathomEnvironments>();
Walk(environment, depth: 0);
Print($"core-1's own section of the configuration: Address = {environment.Targets["core-1"].Configuration["Address"]}, Interval = {environment.Targets["core-1"].Configuration["Interval"] ?? "(inherited)"}");

Layer("5b. The logging policy, as the filter rules the framework applies: a level at a node is a rule on the categories under its path");
foreach (LoggerFilterRule rule in services.GetRequiredService<IOptions<LoggerFilterOptions>>().Value.Rules.Where(r => r.CategoryName?.StartsWith("Fathom.", StringComparison.Ordinal) == true).OrderBy(r => r.CategoryName).ThenBy(r => r.ProviderName))
    Print($"{rule.ProviderName ?? "(every provider)",-16} {rule.CategoryName,-32} {rule.LogLevel}");

Layer("6. The cascade: what one plan becomes at every leaf (environment -> scope -> target -> branch)");
var plan = new FathomPollPlan(["sysName", "sysUpTime", "ifInOctets.1", "ifOperStatus.1"], TimeSpan.FromSeconds(10));
Print($"asked: every {plan.Interval.TotalSeconds}s, {plan.Objects.Count} objects (the wire words are the target's, settled once: see layer 5)");
// Names resolve once, at the top, exactly as Observe does; below that every level compares positions.
FathomPollPlan resolved = plan with { Objects = SnmpMib.Default.Resolve(plan.Objects) };
foreach ((string path, FathomPollPlan effective) in Cascade(environment, resolved, [], environment.Name))
    Print($"{path,-38} every {effective.Interval.TotalSeconds,4}s  offset {effective.Offset.TotalSeconds,4}s  objects {effective.Objects.Count}");

Layer("7. The same, observed: each leaf's first tick shows the stagger each container assigned (four seconds of stream)");
DateTimeOffset started = DateTimeOffset.UtcNow;
var firstTick = new Dictionary<string, DateTimeOffset>();
await using (FathomMonitor monitor = environment.Where(t => t.Name != "vault-1").Observe(plan))
{
    Print($"{monitor.Leaves} leaves polling");
    using var window = new CancellationTokenSource(TimeSpan.FromSeconds(4));
    try
    {
        await foreach (SnmpVariableSample sample in monitor.WithCancellation(window.Token))
        {
            string leaf = $"{sample.Scope}/{sample.Target}/{Branch(sample)}";
            if (!firstTick.ContainsKey(leaf)) firstTick[leaf] = sample.At;
        }
    }
    catch (OperationCanceledException) { /* four seconds are up */ }
}
foreach ((string leaf, DateTimeOffset at) in firstTick.OrderBy(p => p.Value))
    Print($"{leaf,-30} first tick at +{(at - started).TotalSeconds:0.00}s");

Layer("8. The named channel profile, a keyed service — a way to reach a device, not a declaration that it is watched; its community came from a secret file");
ISnmpChannel labCore1 = services.GetRequiredKeyedService<ISnmpChannel>("lab-core-1");
SnmpVariableSet viaProfile = await labCore1.ReadAsync(["sysName"]);
Print($"lab-core-1 -> {labCore1.Target.EndPoint}, timeout {labCore1.Target.Timeout.TotalSeconds}s, community {labCore1.Target.Community} (redacted on its own): sysName.0 = {viaProfile.Get<string>("sysName")}");
Print($"the secret file overrode the YAML's placeholder: {services.GetRequiredService<IConfiguration>()["Fathom:Channels:lab-core-1:Community"] == "public"} (the read above answered only because it did)");

Layer("9. The receiver the configuration declares, opened when the host started, resolved by its name");
ISnmpNotificationReceiver traps = services.GetRequiredKeyedService<ISnmpNotificationReceiver>("traps");
Print($"traps bound at {traps.EndPoint}");
ISnmpNotificationSender toManager = new ServiceCollection().AddSnmpNotificationSender().BuildServiceProvider()
    .GetRequiredService<ISnmpNotificationSenderFactory>().Create(new SnmpTarget { Name = "manager", EndPoint = traps.EndPoint });
await SnmpNotifications.Trap(Oid.Parse("1.3.6.1.6.3.1.1.5.4"), toManager).Add(Oid.Parse("1.3.6.1.2.1.2.2.1.1.3"), SnmpValue.Integer(3)).SendAsync();
await foreach (SnmpNotification trap in traps)
{
    Print($"received {SnmpMib.Default.Describe(trap.TrapOid)}: {string.Join(", ", trap.Varbinds.Select(v => $"{SnmpMib.Default.Describe(v.Oid)} = {v.Value}"))}");
    break;
}

Layer("10. The agent the configuration declares, bound when the host started, resolved by its name as a keyed service");
ISnmpListener sim = services.GetRequiredKeyedService<ISnmpListener>("sim");
ISnmpChannel toSim = services.GetRequiredService<ISnmpChannelFactory>().Create(new SnmpTarget { Name = "sim", EndPoint = sim.EndPoint });
Print($"sim bound at {sim.EndPoint}: sysName.0 = {(await toSim.ReadAsync(["sysName"])).Get<string>("sysName")}");

Layer("11. The watch: the data plane over the configuration's watches, one instance for every consumer that asks");
FathomDataPlane watched = services.GetRequiredService<FathomDataPlane>();
Print($"{watched.Leaves} leaves polling {string.Join(", ", options.Watches["counters"].Objects)} every {options.Watches["counters"].Interval}; same instance again: {ReferenceEquals(watched, services.GetRequiredService<FathomDataPlane>())}");
await foreach (SnmpVariableSample sample in watched.Where(s => s.Target != "vault-1").Take(3))
    Print($"{sample.Environment}/{sample.Scope}/{sample.Target} {sample}");

Layer("12. Reload: edit the file, and the tree follows — the options re-bind, and the environment composes itself again, keeping what did not change");
IOptionsMonitor<FathomConfiguration> monitorOptions = services.GetRequiredService<IOptionsMonitor<FathomConfiguration>>();
FathomEnvironments following = services.GetRequiredService<FathomEnvironments>();
Print($"before: Fathom:Environments:lab:Interval = {monitorOptions.CurrentValue.Environments["lab"].Interval}; the tree's word: {following["lab"].PollOverrides?.Interval}");
var changed = new TaskCompletionSource<TimeSpan?>();
using IDisposable? subscription = monitorOptions.OnChange(o => changed.TrySetResult(o.Environments["lab"].Interval));
await File.WriteAllTextAsync(file, (await File.ReadAllTextAsync(file)).Replace("Interval: 00:00:02              # the environment's word", "Interval: 00:00:09              # the environment's word", StringComparison.Ordinal));
try
{
    TimeSpan? reloaded = await changed.Task.WaitAsync(TimeSpan.FromSeconds(5));
    Print($"after:  Fathom:Environments:lab:Interval = {reloaded}; the tree's word: {following["lab"].PollOverrides?.Interval} (the same root, re-composed; its {watched.Leaves} poll(s) re-paced under the same plane)");
}
catch (TimeoutException)
{
    Print("after:  no change seen within five seconds");
}

Layer("13. Health: the SDK's one check under the host's health service — composed, and every watched target answering");
Microsoft.Extensions.Diagnostics.HealthChecks.HealthReport health = await services.GetRequiredService<Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckService>().CheckHealthAsync();
foreach ((string name, Microsoft.Extensions.Diagnostics.HealthChecks.HealthReportEntry entry) in health.Entries)
    Print($"{name}: {entry.Status} — {entry.Description} ({string.Join(", ", entry.Data.Select(d => $"{d.Key}={d.Value}"))})");
Print($"and the same state in process, folded up the tree: {services.GetRequiredService<FathomDataPlane>().Status}");

Directory.Delete(secrets, recursive: true);
Console.WriteLine();
Console.WriteLine("CONFIGURED-DONE");

// ── walking and cascading ─────────────────────────────────────────────────────────────────────────────

static void Walk(IFathomNode node, int depth)
{
    string pad = new(' ', depth * 3);
    string word = node.PollOverrides is { } o ? $"  says: {Say(o)}" : "  (says nothing)";
    switch (node)
    {
        case IFathomTargetNode target:
            SnmpTarget t = target.Target;
            Print($"{pad}target {t.Name}: {t.EndPoint} {t.Version} timeout {t.Timeout.TotalSeconds}s retries {t.Retries}{(t.User is { } u ? $" user {u.UserName}" : "")}{word}");
            break;
        case IFathomScope scope:
            Print($"{pad}{(depth == 0 ? "context" : depth == 1 ? "environment" : "scope")} {scope.Name}{word}");
            break;
        case ISnmpVariableScope branch:
            Print($"{pad}branch {branch.Branch.Name} ({branch.Branch.Oid}){word}");
            break;
    }

    foreach (IFathomNode child in node.Children) Walk(child, depth + 1);
}

static IEnumerable<(string Path, FathomPollPlan Effective)> Cascade(IFathomNode node, FathomPollPlan plan, List<string> path, string name)
{
    FathomPollPlan mine = plan.With(node.PollOverrides);           // this level's word, applied with the same `With` the tree uses
    path.Add(name);
    if (node is ISnmpVariableScope branch)
    {
        yield return (string.Join("/", path), branch.Refine(mine));   // the branch has the last word, and keeps only its slice
    }
    else
    {
        foreach (IFathomNode child in node.Children)
            foreach (var leaf in Cascade(child, mine, path, child is ISnmpVariableScope b ? b.Branch.Name : (child as FathomContainer)?.Name ?? "?"))
                yield return leaf;
    }
    path.RemoveAt(path.Count - 1);
}

static string Say(FathomPollOverrides o) => string.Join(" ", new[]
{
    o.Interval is { } i ? $"interval {i.TotalSeconds}s" : null,
    o.Stagger is { } s ? $"stagger {s.TotalSeconds}s" : null,
}.Where(x => x is not null));

static string Branch(SnmpVariableSample sample)
    => sample.Object.Oid.StartsWith(SnmpMib.Default.Reference("ifTable").Oid) ? "ifTable" : "system";

// ── the devices ───────────────────────────────────────────────────────────────────────────────────────

static ISnmpListener Serve(string name, int port, int interfaces)
    => Device(name, port, interfaces).Serve(new IPEndPoint(IPAddress.Loopback, port), community: "public");

static SnmpVariableSet SimulatedDevice(string name) => Device(name, 0, 1);

static SnmpVariableSet Device(string name, int port, int interfaces)
{
    var varbinds = new List<Varbind>
    {
        new(Oid.Parse("1.3.6.1.2.1.1.1.0"), SnmpValue.OctetString($"switch {name}")),
        new(Oid.Parse("1.3.6.1.2.1.1.3.0"), SnmpValue.TimeTicks(123456)),
        new(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString(name)),
        new(Oid.Parse("1.3.6.1.2.1.2.1.0"), SnmpValue.Integer(interfaces)),
    };
    for (int i = 1; i <= interfaces; i++)
    {
        varbinds.Add(new Varbind(Oid.Parse($"1.3.6.1.2.1.2.2.1.1.{i}"), SnmpValue.Integer(i)));
        varbinds.Add(new Varbind(Oid.Parse($"1.3.6.1.2.1.2.2.1.2.{i}"), SnmpValue.OctetString($"eth{i - 1}")));
        varbinds.Add(new Varbind(Oid.Parse($"1.3.6.1.2.1.2.2.1.8.{i}"), SnmpValue.Integer(1)));
        varbinds.Add(new Varbind(Oid.Parse($"1.3.6.1.2.1.2.2.1.10.{i}"), SnmpValue.Counter32((uint)(1000 * i + port))));
    }
    return SnmpVariableSet.From(varbinds, SnmpMib.Default);
}

static void Layer(string title)
{
    Console.WriteLine();
    Console.WriteLine($"== {title}");
}

static void Print(string text) => Console.WriteLine($"   {text}");
