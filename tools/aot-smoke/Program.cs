// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom;
using Fathom.Mibs;

// A device served on loopback, a context composed over it, and one typed read: what a trimmed, natively compiled host does.
await using ISnmpListener agent = SnmpVariableSet.From(new SnmpV2Mib.SystemGroup { SysName = "core-1" }).Serve();
await using FathomContext context = FathomContext.From(new FathomConfiguration()
    .Environment("lab", lab => lab.WithInterval(TimeSpan.FromSeconds(1)).Variable("sysName").Target("core-1", agent.EndPoint.ToString()))
    // A configured Where is parsed when the configuration binds: the grammar's members must survive trimming (beta PERF-001).
    .Watch("named", watch => watch.Where("Object.Name.StartsWith(\"sysName\") && Target.StartsWith(\"core\")")));
string name = await context.Environments["lab"].Targets["core-1"].GetValueAsync(SnmpV2Mib.SysName);
Console.WriteLine($"native AOT read sysName.0 = {name}");

using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(10));
SnmpVariableSample? watched = null;
await foreach (SnmpVariableSample sample in context.Plane!.Watch("named").WithCancellation(patience.Token))
{
    watched = sample;
    break;
}

Console.WriteLine($"native AOT watch 'named' = {watched}");
return name == "core-1" && watched is { Target: "core-1" } ? 0 : 1;
