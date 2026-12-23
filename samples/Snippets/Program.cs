// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
// docfx/index.md: the landing page's example is this whole program, shown in its parts (the usings, the device, the
// config beside its YAML, the read); `dotnet run --project samples/Snippets` prints its output.
#region index-usings
using System.Net;
using Fathom;
using Fathom.Mibs;
using Fathom.Snmp;
#endregion

#region index-device
await using ISnmpListener device = SnmpVariableSet.From(
[
    new Varbind(Oid.Parse("1.3.6.1.2.1.1.1.0"), SnmpValue.OctetString("Fathom lab core router")),
    new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1")),
], SnmpMib.Default).Serve(new IPEndPoint(IPAddress.Loopback, 16161), community: "public");
#endregion

FathomConfig config = Configuration();

#region index-read-one-device
await using FathomHost fathom = FathomHost.From(config);
IFathomTargetNode core1 = fathom.Environments.Targets["core-1"];

string name = await core1.GetAsync(SnmpV2Mib.SysName);                 // typed by the MIB: a string, not bytes
string description = await core1.GetAsync(SnmpV2Mib.SysDescr);
Console.WriteLine($"{name}: {description}");
#endregion

#region index-read-every-device
IReadOnlyDictionary<string, string> names = await fathom.Environments.GetAsync(SnmpV2Mib.SysName);
foreach ((string target, string sysName) in names) Console.WriteLine($"{target} = {sysName}");
#endregion

// The config the page shows beside its YAML, returned so ConfigurationPairTests can hold the two to one graph.
[Snippets.ConfigurationExample("index-configuration")]
static FathomConfig Configuration()
{
    #region index-configuration
    FathomConfig config = new FathomConfig()
        .Environment("lab", lab => lab.Target("core-1", "127.0.0.1:16161", t => t.WithCommunity("public")));
    #endregion
    return config;
}
