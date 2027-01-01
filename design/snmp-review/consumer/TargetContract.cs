// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Immutable;
using System.Net;
using Fathom;
using Fathom.Snmp;
using Fathom.Mibs;

int failures = 0;
void Check(bool pass, string description)
{
    Console.WriteLine($"{(pass ? "PASS" : "FAIL")} {description}");
    if (!pass) failures++;
}

var address = new IPEndPoint(IPAddress.Loopback, 21001);
var target = new SnmpTarget { EndPoint = address };
var copy = target with { Retries = 1 };
var before = target.Name;
var index = new Dictionary<SnmpTarget, int> { [target] = 1 };
address.Port = 21002;
Check(target.Name == before && copy.Name == before && index.ContainsKey(target),
    "a caller's endpoint change preserves the target, its copy and the dictionary key");
var observed = target.ResolvedEndPoint;
int oldPort = observed.Port;
observed.Port = 21003;
Check(target.ResolvedEndPoint.Port == oldPort, "changing an endpoint returned by the target leaves it unchanged");

var ordinal = target with { Tags = ImmutableDictionary.Create<string, string>(StringComparer.Ordinal).Add("site", "east") };
var other = target with { Tags = ImmutableDictionary.Create<string, string>(StringComparer.OrdinalIgnoreCase).Add("Site", "east") };
Console.WriteLine($"left == right: {ordinal == other}, right == left: {other == ordinal}");
Check((ordinal == other) == (other == ordinal), "tag comparison is symmetric");
Check(ordinal != other && other != ordinal, "site and Site are different tag keys");
Check(other.Tag("site") == null, "Tag observes ordinal keys regardless of input comparer");
var same = target with { Tags = ImmutableDictionary.Create<string, string>().Add("site", "east") };
Check(ordinal == same && same == ordinal && same.GetHashCode() == ordinal.GetHashCode(), "equal ordinary tags compare and hash alike");

static ISnmpListener Serve(string name) =>
    SnmpVariableSet.From([new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString(name))], SnmpMib.Default)
        .Serve(new IPEndPoint(IPAddress.Loopback, 0), community: "public");
await using var first = Serve("one");
await using var second = Serve("two");
await using var engine = new SnmpEngine();
async Task<string> Read(SnmpTarget device)
{
    await using var channel = engine.CreateChannel(device);
    return await channel.GetAsync(SnmpV2Mib.SysName);
}
var original = new SnmpTarget { EndPoint = new DnsEndPoint("localhost", first.EndPoint.Port), Resolved = first.EndPoint };
var changed = original with { EndPoint = second.EndPoint };
Check(await Read(original) == "one", "explicit resolution works");
var answer = await Read(changed);
Console.WriteLine($"After changing EndPoint: requested two, read {answer}");
Check(answer == "two", "replacing a resolved hostname with a literal uses the new address");
Check(await Read(changed with { Resolved = null }) == "two", "clearing Resolved explicitly selects the new address");
return failures == 0 ? 0 : 1;
