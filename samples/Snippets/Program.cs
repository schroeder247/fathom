// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
// docfx/index.md: the landing page's example is this whole program; `dotnet run --project samples/Snippets` prints its output.
#region index-read-one-device
using System.Net;
using Fathom;
using Fathom.Snmp;

await using ISnmpListener device = SnmpVariableSet.From(
[
    new Varbind(Oid.Parse("1.3.6.1.2.1.1.1.0"), SnmpValue.OctetString("Fathom lab core router"u8.ToArray())),
    new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1"u8.ToArray())),
], SnmpMib.Default).Serve(new IPEndPoint(IPAddress.Loopback, 16161), community: "public");

using FathomContext context = FathomContext.From(new FathomConfiguration()
    .Environment("lab", lab => lab.Target("core-1", "127.0.0.1:16161", t => t.WithCommunity("public"))));

SnmpVariableSet system = await context.Environments.Targets["core-1"].SnapshotAsync("system");
Console.WriteLine(system.Get<string>("sysName.0"));
Console.WriteLine(system.Get<string>("sysDescr.0"));
#endregion
