// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom;
using Fathom.Mibs;
using Fathom.Snmp;
using Microsoft.Extensions.DependencyInjection;

namespace Snippets.Concepts;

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

        FathomScope dcA = FathomScope.Of("dc-a",
        [
            new FathomTargetNode(core1, new SnmpChannel(core1, exchange, new BerSnmpCodec()).WithMib(mib)),
            new FathomTargetNode(core2, new SnmpChannel(core2, exchange, new BerSnmpCodec()).WithMib(mib)),
        ]);
        await using var environment = new FathomEnvironment([dcA], mib: mib, name: "lab");

        await foreach (SnmpValueSample<TimeSpan> up in environment.Watch(SnmpV2Mib.SysUpTime, TimeSpan.FromSeconds(10)))
            Console.WriteLine($"{up.Target} has been up {up.Value}");
        #endregion
#pragma warning restore CA2000
    }

    [ConfigurationExample("composition-through-configuration")]
    public static FathomConfiguration ThroughConfiguration()
    {
        #region composition-through-configuration
        FathomConfiguration configuration = new FathomConfiguration()
            .Environment("lab", lab => lab
                .Variable("sysUpTime", up => up.WithInterval(TimeSpan.FromSeconds(10)))      // what every target beneath pulls
                .Scope("dc-a", scope => scope
                    .Target("core-1", "10.0.0.1")
                    .Target("core-2", "10.0.0.2")));
        #endregion
        return configuration;
    }

    public static async Task ContextAsync(FathomConfiguration configuration)
    {
        #region composition-context
        await using FathomContext context = FathomContext.From(configuration);
        await context.StartAsync();
        await foreach (SnmpVariableSample sample in context.Plane!) Console.WriteLine(sample);
        #endregion
    }

    #region composition-keyed-services
    public sealed record Uplinks([FromKeyedServices("core-1")] IFathomTargetNode Core, [FromKeyedServices("uplink")] ISnmpChannel Channel);
    #endregion
}
