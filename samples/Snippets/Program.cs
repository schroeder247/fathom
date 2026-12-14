// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
// docfx/index.md: the landing page's example is this whole program, shown in three parts (the device, the configuration
// beside its YAML, the read); `dotnet run --project samples/Snippets` prints its output.
#region index-device
using System.Net;
using Fathom;
using Fathom.Snmp;

await using ISnmpListener device = SnmpVariableSet.From(
[
    new Varbind(Oid.Parse("1.3.6.1.2.1.1.1.0"), SnmpValue.OctetString("Fathom lab core router")),
    new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1")),
], SnmpMib.Default).Serve(new IPEndPoint(IPAddress.Loopback, 16161), community: "public");
#endregion

FathomConfiguration configuration = Configuration();

#region index-read-one-device
await using FathomContext context = FathomContext.From(configuration);

SnmpVariableSet system = await context.Environments.Targets["core-1"].SnapshotAsync("system");
Console.WriteLine(system.Get<string>("sysName"));
Console.WriteLine(system.Get<string>("sysDescr"));
#endregion

// The configuration the page shows beside its YAML, returned so ConfigurationPairTests can hold the two to one graph.
[Snippets.ConfigurationExample("index-configuration")]
static FathomConfiguration Configuration()
{
    #region index-configuration
    FathomConfiguration configuration = new FathomConfiguration()
        .Environment("lab", lab => lab.Target("core-1", "127.0.0.1:16161", t => t.WithCommunity("public")));
    #endregion
    return configuration;
}
