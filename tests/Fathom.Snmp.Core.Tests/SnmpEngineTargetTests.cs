// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom.Mibs;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

public sealed class SnmpEngineTargetTests
{
    [Fact]
    public async Task Switching_a_resolved_name_to_a_literal_reaches_the_new_agent()
    {
        static ISnmpListener Serve(string name) => SnmpVariableSet.From(
            [new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString(name))], SnmpMib.Default).Serve();

        await using ISnmpListener first = Serve("one");
        await using ISnmpListener second = Serve("two");
        await using var engine = new SnmpEngine();
        var target = new SnmpTarget { EndPoint = new DnsEndPoint("localhost", first.EndPoint.Port), Resolved = first.EndPoint };
        await using ISnmpChannel original = engine.CreateChannel(target);
        await using ISnmpChannel moved = engine.CreateChannel(target with { EndPoint = second.EndPoint });

        Assert.Equal("two", await moved.GetAsync(SnmpV2Mib.SysName, TestContext.Current.CancellationToken));
        Assert.Equal("one", await original.GetAsync(SnmpV2Mib.SysName, TestContext.Current.CancellationToken));
    }
}
