// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Text;
using Fathom;
using Fathom.Mibs;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

// A vendor's MIB, dropped into Mibs/ and nothing more: the installed package makes it Fathom.Mibs.AcmeFanMib, read from two agents at every level of a tree that
// YAML composed. Exits 1 on the first answer that is not what the agents hold.
await using ISnmpListener one = Agent("fan-1", 4200);
await using ISnmpListener two = Agent("fan-2", 5100);
string yaml = $"""
    Fathom:
      Environments:
        lab:
          Community: public
          Variables: [ {"{"} Objects: [acmeFanTable], Interval: "00:00:00.2" {"}"} ]
          Scopes:
            rack-4:
              Targets:
                fan-1: {"{"} Address: "{one.EndPoint}" {"}"}
                fan-2: {"{"} Address: "{two.EndPoint}" {"}"}
    """;

using var file = new MemoryStream(Encoding.UTF8.GetBytes(yaml));
await using FathomContext context = FathomContext.From(new ConfigurationBuilder().AddYamlStream(file).Build(),
    services => services.AddSnmpMib(mib => mib.With(CompiledMibs.All)));                  // so the YAML can say acmeFanTable
IFathomEnvironment lab = context.Environments["lab"];
IFathomScope rack = lab["rack-4"];
IFathomTargetNode fan = rack["fan-1"];
await using var engine = new SnmpEngine();
await using ISnmpChannel channel = engine.CreateChannel(fan.Target);

Same("channel", 4200u, (await channel.GetAsync(AcmeFanMib.AcmeFanTable))[(1, 1)].AcmeFanSpeed);
Same("client", 4200u, (await fan.GetClient<AcmeFanMib.Client>().GetAcmeFanTableAsync())[(1, 1)].AcmeFanSpeed);
Same("target", 4200u, (await fan.GetAsync(AcmeFanMib.AcmeFanTable))[(1, 1)].AcmeFanSpeed);
Same("scope", 5100u, (await rack.GetAsync(AcmeFanMib.AcmeFanTable))["fan-2"][(1, 1)].AcmeFanSpeed);
Same("environment", 5100u, (await lab.GetAsync(AcmeFanMib.AcmeFanTable))["fan-2"][(1, 1)].AcmeFanSpeed);
Console.WriteLine("package-smoke: every level read the vendor's types");

Wrote("channel", await channel.SetAsync(SnmpV2Mib.SysContact, "channel"));
Wrote("client", await fan.GetClient<SnmpV2Mib.Client>().SetAsync(SnmpV2Mib.SysContact, "client"));
Wrote("target", await fan.SetAsync(SnmpV2Mib.SysContact, "target"));
Wrote("scope", (await rack.SetAsync(SnmpV2Mib.SysContact, "scope"))["fan-2"]);
Wrote("environment", (await lab.SetAsync(SnmpV2Mib.SysContact, "environment"))["fan-2"]);
Console.WriteLine("package-smoke: every level wrote what is beneath it");

TimeSpan often = TimeSpan.FromMilliseconds(200);
Watched("channel", await channel.Watch(AcmeFanMib.AcmeFanTable, often).FirstAsync());
Watched("client", await fan.GetClient<AcmeFanMib.Client>().Watch(AcmeFanMib.AcmeFanTable, often).FirstAsync());
Watched("target", await fan.Watch(AcmeFanMib.AcmeFanTable).FirstAsync());
Watched("scope", await rack.Watch(AcmeFanMib.AcmeFanTable).FirstAsync(row => row.Target == "fan-2"));
Watched("environment", await lab.Watch(AcmeFanMib.AcmeFanTable).FirstAsync(row => row.Target == "fan-2"));
Console.WriteLine("package-smoke: every level watched what the configuration polls");

await using (var receiver = new UdpSnmpNotificationReceiver(new IPEndPoint(IPAddress.Loopback, 0)))
{
    using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    ISnmpNotificationSender sender = context.Services.GetRequiredService<ISnmpNotificationSenderFactory>().Create(new SnmpTarget { Name = "manager", EndPoint = receiver.EndPoint });
    await sender.Trap(new AcmeFanMib.AcmeFanFailedNotification { Index = Oid.Parse("1.1"), AcmeFanHealthy = AcmeFanMib.AcmeFanHealthyValue.Failing }).SendAsync();
    AcmeFanMib.AcmeFanFailedNotification failed = (await receiver.OfType(AcmeFanMib.AcmeFanFailed).FirstAsync(patience.Token)).Value;
    if (failed is not { AcmeFanHealthy: AcmeFanMib.AcmeFanHealthyValue.Failing }) throw new InvalidOperationException($"a trap arrived as {failed}");
}

Console.WriteLine("package-smoke: a trap arrived as the vendor's type");

static ISnmpListener Agent(string name, uint speed)
    => SnmpVariableSet.From(new SnmpV2Mib.SystemGroup { SysName = name, SysContact = "nobody" })
        .With(SnmpVariableSet.From([new AcmeFanMib.AcmeFanEntry { Index = Oid.Parse("1.1"), AcmeFanSpeed = new Gauge32(speed) }]))
        .Serve(new IPEndPoint(IPAddress.Loopback, 0), "public", writeCommunity: "public");

static void Watched(string level, SnmpRowSample<AcmeFanMib.AcmeFanEntry> row)
    => Same($"{level} watch", row.Target == "fan-2" ? 5100u : 4200u, row.Row.AcmeFanSpeed);

static void Wrote(string level, string held)
{
    if (held != level) throw new InvalidOperationException($"{level}: wrote '{level}', and the agent holds '{held}'");
    Console.WriteLine($"ok  {level} wrote sysContact.0");
}

static void Same(string level, uint expected, Gauge32? actual)
{
    if (actual?.Value != expected) throw new InvalidOperationException($"{level}: expected {expected}, read {actual}");
    Console.WriteLine($"ok  {level} reads acmeFanSpeed.1.1 = {actual}");
}
