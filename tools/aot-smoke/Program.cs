// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom;
using Fathom.Mibs;
using Fathom.Snmp;

// What a trimmed, natively compiled host does, each claim checked by doing it: a device served on loopback, a
// context composed over it, a typed scalar and a typed table read, a watch whose Where is configured text, a secret
// that stays masked by key and in JSON, and a bound that is refused at start.
IfMib.IfEntry[] ports = [new() { Index = Oid.Parse("1"), IfIndex = 1, IfDescr = "Gi1/0/1", IfOperStatus = IfMib.IfOperStatusValue.Up }];
await using ISnmpListener agent = SnmpVariableSet.From(ports).With(SnmpVariableSet.From(new SnmpV2Mib.SystemGroup { SysName = "core-1" })).Serve(community: "s3cret-read");
FathomConfiguration configuration = new FathomConfiguration()
    .Environment("lab", lab => lab.WithCommunity("s3cret-read").Assign("patient").WithInterval(TimeSpan.FromSeconds(1)).Variable("sysName").Target("core-1", agent.EndPoint.ToString()))
    // A configured Where is parsed when the configuration binds: the grammar's members must survive trimming (beta PERF-001).
    .Watch("named", watch => watch.Where("Object.Name.StartsWith(\"sysName\") && Target.StartsWith(\"core\")").WithSinks("audit"))
    // Every other place a condition is written as text, so each is compiled and run in this binary too: a
    // policy's condition over the target, and a sink's over the sample.
    .Policy("patient", policy => policy.Where("Name.StartsWith(\"core\")").Modify(set => set.WithRetries(3)))
    .Sink("audit", audit => audit.WithKind("log").Where("Object.Name.StartsWith(\"sysName\")"));
await using FathomContext context = FathomContext.From(configuration);
var failures = new List<string>();

string name = await context.Environments["lab"].Targets["core-1"].GetAsync(SnmpV2Mib.SysName);
Console.WriteLine($"native AOT read sysName.0 = {name}");
if (name != "core-1") failures.Add("the typed scalar read");
if (context.Environments["lab"].Targets["core-1"].Target.Retries != 3) failures.Add("the policy written as text");

// A typed table: rows bound to the generated record, with no reflection the compiler could not see.
IReadOnlyDictionary<int, IfMib.IfEntry> rows = await context.Environments["lab"].Targets["core-1"].GetAsync(IfMib.IfTable);
Console.WriteLine($"native AOT read ifTable = {rows.Count} row(s), ifDescr.1 = {(rows.TryGetValue(1, out IfMib.IfEntry? port) ? port.IfDescr : null)}");
if (port is not { IfDescr: "Gi1/0/1", IfOperStatus: IfMib.IfOperStatusValue.Up }) failures.Add("the typed table read");

using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(10));
SnmpVariableSample? watched = null;
await foreach (SnmpVariableSample sample in context.Plane!.Watch("named").WithCancellation(patience.Token))
{
    watched = sample;
    break;
}

Console.WriteLine($"native AOT watch 'named' = {watched}");
if (watched is not { Target: "core-1" }) failures.Add("the configured watch");

// A secret stays one: read by its key and written as JSON, the community never appears. The marked models are
// named to the registry, so the marks survive trimming (design review AOT-03).
string? byKey = context["Environments:lab:Community"];
string json = FathomConfiguration.ToRedactedJson(configuration);
Console.WriteLine($"native AOT community by key = {byKey}");
if (byKey is null or "s3cret-read") failures.Add("the community masked by key");
if (json.Contains("s3cret-read", StringComparison.Ordinal) || !json.Contains("lab", StringComparison.Ordinal)) failures.Add("the community masked in JSON");

// A bound written as an annotation is enforced by a generated validator, not by reflection (design review AOT-02).
try
{
    await using FathomContext refused = FathomContext.From(new FathomConfiguration().Agent("flood", flood => { flood.Bind = "127.0.0.1:0"; flood.Concurrency = 5_000_000; }));
    failures.Add("an agent's Concurrency of 5,000,000 refused");
}
catch (InvalidOperationException invalid) when (invalid.Message.Contains("Concurrency", StringComparison.Ordinal))
{
    Console.WriteLine($"native AOT refused: {invalid.Message}");
}

foreach (string failure in failures) Console.Error.WriteLine($"FAILED: {failure}");
return failures.Count;
