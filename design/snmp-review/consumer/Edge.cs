// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Net.Sockets;
using System.Text;
using Fathom;
using Fathom.Mibs;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;

int failed = 0, passed = 0;
async Task Test(string name, Func<Task<bool>> check)
{
    try
    {
        if (await check().WaitAsync(TimeSpan.FromSeconds(10)))
        {
            Console.WriteLine("PASS " + name);
            passed++;
            return;
        }
        Console.WriteLine("FAIL " + name);
    }
    catch (Exception ex) { Console.WriteLine($"ERROR {name} {ex.GetType().Name} {ex.Message}"); }
    failed++;
}

static async Task<bool> Throws<T>(Func<Task> run) where T : Exception
{
    try { await run(); return false; }
    catch (T) { return true; }
}

static Varbind Cell(string suffix, SnmpValue value) => new(Oid.Parse("1.3.6.1.2.1." + suffix), value);
static ISnmpListener Lab(params Varbind[] values) =>
    SnmpVariableSet.From(values, SnmpMib.Default).Serve(new IPEndPoint(IPAddress.Loopback, 0), community: "public");

await using var full = Lab(
    Cell("1.5.0", SnmpValue.OctetString("one")),
    Cell("1.3.0", SnmpValue.TimeTicks(0)),
    Cell("2.1.0", SnmpValue.Integer(1)),
    Cell("2.2.1.1.7", SnmpValue.Integer(7)),
    Cell("2.2.1.2.7", SnmpValue.OctetString("test7")),
    Cell("2.2.1.10.7", SnmpValue.Counter32(uint.MaxValue)));
await using var empty = Lab(Cell("1.1.0", SnmpValue.OctetString("empty")));
// Own a bound endpoint that consumes no messages for the silent-target control.
using var silent = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
var config = new FathomConfig().Environment("L", e => e.WithCommunity("public")
    .WithTimeout(TimeSpan.FromMilliseconds(400)).WithRetries(0)
    .Variable("sysName", v => v.WithInterval(TimeSpan.FromMilliseconds(100)))
    .Target("full", full.EndPoint.ToString())
    .Target("empty", empty.EndPoint.ToString())
    .Target("silent", silent.Client.LocalEndPoint!.ToString()!));
await using var host = FathomHost.From(config);
var scope = host.Environments["L"];
var device = scope.Targets["full"];
var missing = scope.Targets["empty"];
var dark = scope.Targets["silent"];
await Test("typed and named match", async () =>
    await device.GetAsync(SnmpV2Mib.SysName) == (await device.GetVariablesAsync(["sysName.0"])).Get<string>("sysName"));
await Test("missing required scalar", () => Throws<SnmpNoSuchObjectException>(async () => await missing.GetAsync(SnmpV2Mib.SysName)));
await Test("missing reference is null", async () => await missing.GetOrDefaultAsync(SnmpV2Mib.SysName) is null);
await Test("missing struct is null", async () => await missing.GetOrDefaultAsync(SnmpV2Mib.SysUpTime) is null);
await Test("zero is present", async () => await device.GetOrDefaultAsync(SnmpV2Mib.SysUpTime) == TimeSpan.Zero);
await Test("timeout differs from missing", () => Throws<SnmpUnreachableException>(async () => await dark.GetOrDefaultAsync(SnmpV2Mib.SysName)));
await Test("sparse table row and cell agree", async () =>
    (await device.GetAsync(IfMib.IfTable))[7].IfDescr == (await device.GetAsync(IfMib.IfEntry.Key(7))).IfDescr &&
    (await device.GetAsync(IfMib.IfTable))[7].IfInOctets == await device.GetAsync(IfMib.IfInOctets, IfMib.IfEntry.Key(7)));
await Test("scope omits absent and silent scalars", async () =>
{
    var names = await scope.GetAsync(SnmpV2Mib.SysName);
    return names.Count == 1 && names["FULL"] == "one";
});
await Test("scope preserves empty table but omits timeout", async () =>
{
    var tables = await scope.GetAsync(IfMib.IfTable);
    return tables.Count == 2 && tables["EMPTY"].Count == 0 && tables["full"][7].IfDescr == "test7";
});
await Test("scope omits absent and silent rows", async () =>
{
    var rows = await scope.GetAsync(IfMib.IfEntry.Key(7));
    return rows.Count == 1 && rows["full"].IfDescr == "test7";
});
await Test("typed GET observes precancellation", () => Throws<OperationCanceledException>(async () => await device.GetAsync(SnmpV2Mib.SysName, new CancellationToken(true))));
await Test("scope GET observes precancellation", () => Throws<OperationCanceledException>(async () => await scope.GetAsync(SnmpV2Mib.SysName, new CancellationToken(true))));
await Test("early walk exit permits another read", async () =>
{
    await foreach (var item in device.WalkAsync("ifTable")) break;
    return await device.GetAsync(SnmpV2Mib.SysName) == "one";
});
await Test("overlapping readers can leave independently", async () =>
{
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(4));
    var take1 = device.Watch(SnmpV2Mib.SysName, deadline.Token).Take(1).ToListAsync().AsTask();
    var take3 = device.Watch(SnmpV2Mib.SysName, deadline.Token).Take(3).ToListAsync().AsTask();
    await Task.WhenAll(take1, take3);
    return take1.Result.Count == 1 && take3.Result.Count == 3 && take3.Result.All(x => x.Value == "one");
});
await Test("missing poll explains how to configure one", async () =>
{
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
    try { await device.Watch(SnmpV2Mib.SysUpTime, deadline.Token).FirstAsync(); return false; }
    catch (InvalidOperationException ex) { Console.WriteLine(ex.Message); return ex.Message.Contains("Variables"); }
});
await Test("quickstart YAML matches code-first", async () =>
{
    string yaml = $"""
        Fathom:
          Environments:
            lab:
              Variables:
                - Objects: [sysUpTime]
                  Interval: 2s
              Targets:
                core-1:
                  Address: {full.EndPoint}
                  Community: public
        """;
    using var stream = new MemoryStream(Encoding.UTF8.GetBytes(yaml));
    using var root = new ConfigurationManager();
    root.AddYamlStream(stream);
    await using var other = FathomHost.From(root);
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    return (await other.Environments.Watch(SnmpV2Mib.SysUpTime, deadline.Token).FirstAsync()).Value == TimeSpan.Zero;
});
Console.WriteLine($"Passed {passed}, failed {failed}");
return failed == 0 ? 0 : 1;
