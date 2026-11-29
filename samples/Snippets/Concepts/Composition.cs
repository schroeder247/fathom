// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom.Snmp;
using Microsoft.Extensions.DependencyInjection;

namespace Fathom.Samples.Snippets.Concepts;

// docfx/articles/concepts/composition.md: the same graph by hand and through the container.
internal static class Composition
{
    public static async Task ByHandAsync()
    {
        // CA2000 cannot follow a node into a collection expression: the scope disposes the nodes it is given, and the
        // environment disposes the scope.
#pragma warning disable CA2000
        #region composition-by-hand
        await using var exchange = new UdpSnmpExchange();
        SnmpMib mib = SnmpMib.Default;
        var core1 = new SnmpTarget { Name = "core-1", EndPoint = IPEndPoint.Parse("10.0.0.1:161"), Community = "public" };
        var core2 = new SnmpTarget { Name = "core-2", EndPoint = IPEndPoint.Parse("10.0.0.2:161"), Community = "public" };

        SnmpScope dcA = SnmpScope.Of("dc-a",
        [
            new SnmpTargetNode(core1, new SnmpChannel(core1, exchange, new BerSnmpCodec()).WithMib(mib)),
            new SnmpTargetNode(core2, new SnmpChannel(core2, exchange, new BerSnmpCodec()).WithMib(mib)),
        ]);
        await using var environment = new SnmpEnvironment([dcA], mib: mib, name: "lab");

        await using SnmpMonitor monitor = environment.Observe(new SnmpPollPlan(["sysUpTime.0"], TimeSpan.FromSeconds(10)));
        #endregion
#pragma warning restore CA2000
    }

    public static async Task ThroughConfigurationAsync()
    {
        #region composition-through-configuration
        FathomConfiguration configuration = new FathomConfiguration()
            .Environment("lab", lab => lab.Scope("dc-a", scope => scope
                .Target("core-1", "10.0.0.1")
                .Target("core-2", "10.0.0.2")))
            .Watch("up", watch => watch.WithInterval(TimeSpan.FromSeconds(10)).WithObjects("sysUpTime.0"));

        using FathomContext context = FathomContext.From(configuration);
        await context.StartAsync();
        await foreach (SnmpVariableSample sample in context.Plane!) Console.WriteLine(sample);
        #endregion
    }

    #region composition-keyed-services
    public sealed record Uplinks([FromKeyedServices("core-1")] ISnmpTargetNode Core, [FromKeyedServices("uplink")] ISnmpChannel Channel);
    #endregion
}
