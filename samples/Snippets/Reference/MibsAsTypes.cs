// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Net.NetworkInformation;
using Fathom;
using Fathom.Mibs;
using Fathom.Snmp;
using Microsoft.Extensions.DependencyInjection;

// The directory example: ACME-FAN-MIB, the one module given to this compiler, is declared by AcmeFanMib below and
// so stays that class's; the attribute compiles any other module dropped into Mibs/ into Acme.Mibs.
#region mibs-as-types-directory
[assembly: MibModules(Namespace = "Acme.Mibs")]
#endregion

namespace Snippets.Reference;

// The generator fills a namespace-level partial class, so a [MibModule] class is declared beside the page's class.
#region mibs-as-types-any-module
[MibModule("ACME-FAN-MIB")]
public static partial class AcmeFanMib;
#endregion

// docfx/articles/reference/mibs-as-types.md: a module is a class the build fills.
internal static class MibsAsTypes
{
    public static async Task<SnmpV2Mib.SystemGroup> StandardModulesAsync(ISnmpChannel device, IFathomScope scope)
    {
        #region mibs-as-types-standard-modules
        string name = await device.GetValueAsync(SnmpV2Mib.SysName);                                   // MibScalar<string>
        SnmpV2Mib.SystemGroup system = await device.GetValueAsync(SnmpV2Mib.System);                   // one GET, one record
        IReadOnlyDictionary<int, IfMib.IfEntry> ports = await device.TableAsync(IfMib.IfTable);        // rows, keyed by ifIndex
        IfMib.IfEntry port = await device.RowAsync(IfMib.IfEntry.Key(ifIndex: 3));                     // one row, by its INDEX
        PhysicalAddress mac = await device.GetValueAsync(IfMib.IfPhysAddress, IfMib.IfEntry.Key(3));   // one cell

        string? uplink = ports[3].IfDescr;                                                             // a row by its INDEX
        var down = ports.Values.Where(p => p.IfOperStatus == IfMib.IfOperStatusValue.Down);            // LINQ over records

        await foreach (SnmpRowSample<IfMib.IfEntry> tick in scope.Observe(IfMib.IfTable, TimeSpan.FromMinutes(1)))
            Console.WriteLine($"{tick.Target} {tick.Row.IfDescr} {tick.Row.IfOperStatus}");
        #endregion
        return system;
    }

    public static void RowKeys()
    {
        #region mibs-as-types-row-keys
        Console.WriteLine(IfMib.IfEntry.Key(ifIndex: 3));                                                                // prints: 3
        Console.WriteLine(IpMib.IpNetToPhysicalEntry.Key(3, IpMib.InetAddressType.Ipv4, IPAddress.Parse("10.0.0.1")));   // prints: 3.1.4.10.0.0.1
        Console.WriteLine(BridgeMib.Dot1dTpFdbEntry.Key(PhysicalAddress.Parse("00-1A-2B-3C-4D-5E")));                    // prints: 0.26.43.60.77.94
        #endregion
    }

    public static async Task ScopeReadsAsync(FathomContext context, IFathomScope site)
    {
        #region mibs-as-types-scope-reads
        IReadOnlyDictionary<string, string> names = await context.Environments["lab"]["dallas"].GetValueAsync(SnmpV2Mib.SysName);
        IReadOnlyDictionary<string, IReadOnlyDictionary<int, IfMib.IfEntry>> ports = await site.TableAsync(IfMib.IfTable);
        #endregion
    }

    public static async Task SnapshotAsync(IFathomTargetNode core1, FathomContext context)
    {
        #region mibs-as-types-snapshot
        IfMib.Snapshot ifMib = await core1.SnapshotAsync<IfMib.Snapshot>();

        string? name = ifMib.IfTable[3].IfDescr;                        // ifTable keyed by ifIndex, an int
        string? alias = ifMib.IfXTable[3].IfAlias;                      // ifXTable AUGMENTS ifEntry: the same key
        IpMib.Snapshot ipMib = await core1.SnapshotAsync<IpMib.Snapshot>();
        var arp = ipMib.IpNetToPhysicalTable[(3, IpMib.InetAddressType.Ipv4, IPAddress.Parse("10.0.0.9"))];

        IReadOnlyDictionary<string, IfMib.Snapshot> site = await context.Environments["lab"]["dallas"].SnapshotAsync<IfMib.Snapshot>();
        #endregion
    }

    public static void ClientServices(IServiceCollection services)
    {
        #region mibs-as-types-client-services
        services.AddSnmpClient<AcmeFanMib.Client>();                                              // any device by its name: a target in the tree
        services.AddSnmpClient<AcmeFanMib.Client>("bench", target => target.Address = "10.9.0.5")   // a device outside the tree: Channels:bench
            .AddDecorator(channel => channel.AsReadOnly());
        #endregion
    }

    #region mibs-as-types-client-consumer
    public sealed class FanDashboard([FromKeyedServices("fan-1")] AcmeFanMib.Client fans)
    {
        public async Task<uint> SpeedAsync(int tray, int slot) => (await fans.GetAcmeFanEntryAsync(tray, slot)).AcmeFanSpeed;
    }
    #endregion

    public static async Task<int?> ConformanceAsync(FathomContext context)
    {
        #region mibs-as-types-conformance
        IFathomTargetNode core = context.Environments.Targets["core-1"];
        bool compliant = core.Implements<IfMib.IIfCompliance3>();                         // what the device said when it was identified
        if (core.TryAs(out IfMib.IIfGeneralInformationGroup? interfaces))                 // IF-MIB's client, as the group it implements
        {
            await using var lent = (IfMib.Client)interfaces;
            return await interfaces.GetIfNumberAsync();
        }
        #endregion
        return compliant ? 0 : null;
    }

    public static AcmeFanMib.Client ClientFromTheTree(FathomContext context)
    {
        #region mibs-as-types-client-tree
        AcmeFanMib.Client fan = context.Environments.Targets["fan-1"].GetClient<AcmeFanMib.Client>();   // over the target's own channel, lent
        #endregion
        return fan;
    }

    public static async Task ClientsOfAScopeAsync(FathomContext context)
    {
        #region mibs-as-types-client-scope
        IFathomScope dallas = context.Environments["lab"]["dallas"];
        Dictionary<string, AcmeFanMib.Client> fans = dallas.ToDictionary(target => target.Name, target => target.GetClient<AcmeFanMib.Client>());   // a client per target
        IReadOnlyDictionary<string, IReadOnlyDictionary<(int, int), AcmeFanMib.AcmeFanEntry>> tables = await dallas.TableAsync(AcmeFanMib.AcmeFanTable);   // one read, one answer per target
        #endregion
    }

    public static async Task ClientAsync(ISnmpChannel channel)
    {
        #region mibs-as-types-client
        await using var fans = new AcmeFanMib.Client(channel);                                           // any channel, one built by hand included
        IReadOnlyDictionary<(int, int), AcmeFanMib.AcmeFanEntry> rows = await fans.GetAcmeFanTableAsync();   // keyed by (tray, slot)
        AcmeFanMib.AcmeFanEntry fan = await fans.GetAcmeFanEntryAsync(2, 5);                             // one row, by its INDEX
        await foreach (SnmpVariableSample sample in fans.WalkAsync(AcmeFanMib.AcmeFanTable))
            Console.WriteLine(sample);                                                                   // prints: acmeFanSpeed.2.5 = 4200
        #endregion
    }

    public static async Task ClientUnknownAsync(AcmeFanMib.Client fans)
    {
        #region mibs-as-types-client-unknown
        await foreach (SnmpVariableSample sample in fans.WalkAsync("1.3.6.1.4.1.99999.9"))
            Console.WriteLine(sample);                                                                   // prints: enterprises.99999.9.0 = rev-b
        #endregion
    }

    public static ISnmpChannel CompiledNames(ISnmpChannel channel, IServiceCollection services)
    {
        #region mibs-as-types-compiled-names
        ISnmpChannel named = channel.WithMib(SnmpMib.Default.With(AcmeFanMib.Module));   // a walk of AcmeFanMib.AcmeFanTable reads acmeFanSpeed.2.5 = 4200
        services.AddSnmpMib(mib => mib.With(AcmeFanMib.Module));                          // a container's MIB, the same way
        #endregion
        return named;
    }

    public static async Task ServeRecordsAsync(SnmpV2Mib.SystemGroup system)
    {
        #region mibs-as-types-serve-records
        IfMib.IfEntry[] ports = [new() { Index = Oid.Parse("1"), IfIndex = 1, IfDescr = "Gi1/0/1", IfOperStatus = IfMib.IfOperStatusValue.Up }];
        await using ISnmpListener twin = SnmpVariableSet.From(ports).With(SnmpVariableSet.From(system)).Serve(community: "public");
        #endregion
    }
}
