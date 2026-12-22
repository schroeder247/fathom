// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Text;
using Fathom;
using Fathom.Mibs;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using PackageSmoke;

// A vendor's MIB, compiled by the installed package's generator, read from two agents at every level of a tree that
// YAML composed. Exits 1 on the first answer that is not what the agents hold.
await using ISnmpListener one = Agent("fan-1", 4200);
await using ISnmpListener two = Agent("fan-2", 5100);
string yaml = $"""
    Fathom:
      Environments:
        lab:
          Community: public
          Scopes:
            rack-4:
              Targets:
                fan-1: {"{"} Address: "{one.EndPoint}" {"}"}
                fan-2: {"{"} Address: "{two.EndPoint}" {"}"}
    """;

using var file = new MemoryStream(Encoding.UTF8.GetBytes(yaml));
await using FathomContext context = FathomContext.From(new ConfigurationBuilder().AddYamlStream(file).Build());
IFathomEnvironment lab = context.Environments["lab"];
IFathomScope rack = lab["rack-4"];
IFathomTargetNode fan = rack["fan-1"];
await using var engine = new SnmpEngine();
await using ISnmpChannel channel = engine.CreateChannel(fan.Target);

Same("channel", 4200u, (await channel.TableAsync(AcmeFanMib.AcmeFanTable))[(1, 1)].AcmeFanSpeed);
Same("client", 4200u, (await fan.GetClient<AcmeFanMib.Client>().GetAcmeFanTableAsync())[(1, 1)].AcmeFanSpeed);
Same("target", 4200u, (await fan.TableAsync(AcmeFanMib.AcmeFanTable))[(1, 1)].AcmeFanSpeed);
Same("scope", 5100u, (await rack.TableAsync(AcmeFanMib.AcmeFanTable))["fan-2"][(1, 1)].AcmeFanSpeed);
Same("environment", 5100u, (await lab.TableAsync(AcmeFanMib.AcmeFanTable))["fan-2"][(1, 1)].AcmeFanSpeed);
Console.WriteLine("package-smoke: every level read the vendor's types");

static ISnmpListener Agent(string name, uint speed)
    => SnmpVariableSet.From(new SnmpV2Mib.SystemGroup { SysName = name })
        .With(SnmpVariableSet.From([new AcmeFanMib.AcmeFanEntry { Index = Oid.Parse("1.1"), AcmeFanSpeed = new Gauge32(speed) }]))
        .Serve(new IPEndPoint(IPAddress.Loopback, 0), "public", writeCommunity: "public");

static void Same(string level, uint expected, Gauge32? actual)
{
    if (actual?.Value != expected) throw new InvalidOperationException($"{level}: expected {expected}, read {actual}");
    Console.WriteLine($"ok  {level} reads acmeFanSpeed.1.1 = {actual}");
}

namespace PackageSmoke
{
    /// <summary>The vendor's module, filled by the generator inside the installed package.</summary>
    [MibModule("ACME-FAN-MIB")]
    public static partial class AcmeFanMib;
}
