// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom;
using Fathom.Mibs;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

// ── 1. Three agents, served in this process, so the tour runs anywhere ──────────────────────────────
await using ISnmpListener core1 = Serve("core-1", 16161, interfaces: 2);
await using ISnmpListener core2 = Serve("core-2", 16162, interfaces: 3);
await using ISnmpListener edge1 = Serve("edge-1", 16163, interfaces: 1);

// ── 2. The deployment is a configuration. fathom.yaml binds to the one options graph; DI composes the tree ──
IConfiguration configuration = new ConfigurationBuilder()
    .SetBasePath(AppContext.BaseDirectory)
    .AddYamlFile("fathom.yaml")
    .Build();

await using ServiceProvider services = new ServiceCollection()
    .AddFathom(configuration)
    .BuildServiceProvider();

FathomEnvironment environment = services.GetRequiredService<FathomEnvironments>()["lab"];

Section("The tree the configuration describes");
foreach (IFathomScope scope in environment.Scopes)
    Line($"{scope.Name,-5} interval={Describe(scope.PollOverrides?.Interval)}  targets: {string.Join(", ", scope.Targets.Select(node => node.Target).Select(t => $"{t.Name}@{t.EndPoint}"))}");

Section("Indexers: a scope is a collection of targets; a target is a node with branches");
IFathomTargetNode core = environment.Scopes["dc-a"]["core-1"];
Line($"environment.Scopes[\"dc-a\"][\"core-1\"] -> {core.Target.Name} at {core.Target.EndPoint}, branches: {string.Join(", ", core.Variables.Select(b => b.Branch.Name))}");

Section("LINQ over the set: Where narrows to a scope, with every verb still on it");
IFathomScope cores = environment.Where(target => target.Name.StartsWith("core", StringComparison.Ordinal));
Line($"environment.Where(name starts with \"core\") -> {cores.Count} targets: {string.Join(", ", cores.Select(node => node.Target.Name))}");

Section("One read across everything beneath a node — merged, each sample stamped with where it came from");
await foreach (SnmpVariableSample sample in environment.GetAsync(["sysName", "sysUpTime"]))
    Line($"{sample.Scope,-5} {sample.Target,-7} {sample.Object.Name,-14} = {sample.Value}");

Section("The same verb on the narrowed scope");
await foreach (SnmpVariableSample sample in cores.GetAsync(["sysName"]))
    Line($"{sample.Scope,-5} {sample.Target,-7} {sample.Object.Name,-14} = {sample.Value}");

Section("A walk of ifTable across dc-a, grouped by target with async LINQ");
await foreach (var group in environment.Scopes["dc-a"].WalkAsync("ifTable").GroupBy(sample => sample.Target))
    Line($"{group.Key}: {group.Count()} cells");

Section("A snapshot is a value set, indexed by name");
SnmpVariableSet system = await core.SnapshotAsync("system");
Line($"core-1: sysDescr.0 = {system["sysDescr"]}; sysName.0 as string = {system.Get<string>("sysName")}");

Section("A table is rows");
SnmpTable table = await environment.Scopes["dc-a"]["core-2"].TableAsync("ifTable");
Line($"core-2 ifTable: {table.Count} rows");

// ── 3. Policies travel down. The plan asks for a ten-second cadence; the configuration's levels refine it ──
Section("Observe: the plan refines through environment -> scope -> target -> branch; dc-a says 5 s, its ifTable branch says 2 s, dc-b inherits 10 s");
var plan = new FathomPollPlan(["sysName", "sysUpTime", "ifInOctets.1", "ifOperStatus.1"], TimeSpan.FromSeconds(10));
await using FathomMonitor monitor = environment.Observe(plan);
Line($"{monitor.Leaves} polling leaves — one per branch that matches the plan, per target");
using (var probe = new CancellationTokenSource(TimeSpan.FromSeconds(8)))
{
    int n = 0;
    try { await foreach (SnmpVariableSample x in monitor.WithCancellation(probe.Token)) { Line($"  PROBE {x.Scope} {x.Target} {x.Object.Oid} = {x.Value} at {x.At:HH:mm:ss.fff}"); if (++n == 14) break; } }
    catch (OperationCanceledException) { Line("  PROBE: stream ended by timeout"); }
}
Section("Async LINQ over the live stream: the first three interface counters seen in dc-a");
Oid ifInOctets = SnmpMib.Default.Reference("ifInOctets").Oid;
await foreach (SnmpVariableSample sample in monitor.Where(s => s.Scope == "dc-a" && s.Object.Oid.StartsWith(ifInOctets)).Take(3))
    Line($"{sample.Target,-7} {sample.Object.Name,-14} = {sample.Value}");

Section("Nine seconds of the stream, then what each leaf's cadence turned out to be");
DateTimeOffset started = DateTimeOffset.UtcNow;
var seen = new List<SnmpVariableSample>();
using var nineSeconds = new CancellationTokenSource(TimeSpan.FromSeconds(9));
try
{
    await foreach (SnmpVariableSample sample in monitor.WithCancellation(nineSeconds.Token))
    {
        seen.Add(sample);
        Line($"+{(sample.At - started).TotalSeconds,5:0.0}s {sample.Scope,-5} {sample.Target,-7} {sample.Object.Name,-14} = {sample.Value}");
    }
}
catch (OperationCanceledException)
{
    // nine seconds are up
}

Section("Cadence per (scope, target, branch), measured from the samples' timestamps");
Oid ifTable = SnmpMib.Default.Reference("ifTable").Oid;
foreach (var leaf in seen
    .GroupBy(s => (s.Scope, s.Target, Branch: s.Object.Oid.StartsWith(ifTable) ? "ifTable" : "system"))
    .OrderBy(g => g.Key.Scope).ThenBy(g => g.Key.Target).ThenBy(g => g.Key.Branch))
{
    List<DateTimeOffset> ticks = leaf.Select(s => s.At).Distinct().Order().ToList();
    string cadence = ticks.Count > 1 ? $"every ~{(ticks[^1] - ticks[0]).TotalSeconds / (ticks.Count - 1):0.0}s" : "one tick";
    Line($"{leaf.Key.Scope,-5} {leaf.Key.Target,-7} {leaf.Key.Branch,-8} {ticks.Count} ticks, {cadence}, first at +{(ticks[0] - started).TotalSeconds:0.0}s");
}

Console.WriteLine();
Console.WriteLine("TOUR-DONE");

// ── helpers ───────────────────────────────────────────────────────────────────────────────────────────

static ISnmpListener Serve(string name, int port, int interfaces)
{
    // Each OID named by its object in the typed modules (SNMPv2-MIB, IF-MIB) -- a scalar's Instance is its .0, a
    // column's Instance(i) its row i -- never a dotted string.
    var varbinds = new List<Varbind>
    {
        new(SnmpV2Mib.SysDescr.Instance.ToOid(), SnmpValue.OctetString($"tour switch {name}")),
        new(SnmpV2Mib.SysUpTime.Instance.ToOid(), SnmpValue.TimeTicks(123456)),
        new(SnmpV2Mib.SysName.Instance.ToOid(), SnmpValue.OctetString(name)),
        new(IfMib.IfNumber.Instance.ToOid(), SnmpValue.Integer(interfaces)),
    };
    for (int i = 1; i <= interfaces; i++)
    {
        varbinds.Add(new Varbind(IfMib.IfIndex.Instance((uint)i).ToOid(), SnmpValue.Integer(i)));
        varbinds.Add(new Varbind(IfMib.IfDescr.Instance((uint)i).ToOid(), SnmpValue.OctetString($"eth{i - 1}")));
        varbinds.Add(new Varbind(IfMib.IfOperStatus.Instance((uint)i).ToOid(), SnmpValue.Integer(1)));
        varbinds.Add(new Varbind(IfMib.IfInOctets.Instance((uint)i).ToOid(), SnmpValue.Counter32((uint)(1000 * i + port))));
    }
    return SnmpVariableSet.From(varbinds, SnmpMib.Default).Serve(new IPEndPoint(IPAddress.Loopback, port), community: "public");
}

static string Describe(TimeSpan? interval) => interval is { } value ? $"{value.TotalSeconds:0}s" : "(inherits)";

static void Section(string title)
{
    Console.WriteLine();
    Console.WriteLine($"== {title}");
}

static void Line(string text) => Console.WriteLine(text);
