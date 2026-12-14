// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom;
using Fathom.Mibs;
using Fathom.Snmp;
using Microsoft.Extensions.DependencyInjection;

namespace Snippets.HowTo;

// docfx/articles/how-to/typed-mibs.md: the corpus, the generated types, a hand-written binding, vendor MIB text.
internal static class TypedMibs
{
    public static void ExploreCorpus(SnmpMib mib)
    {
        #region typed-mibs-explore-corpus
        MibNode node = mib.Find("ifInOctets")!;
        Console.WriteLine($"{node.Name} {node.Oid} {node.Kind} {node.Syntax} {node.Access} ({node.Module})");
        Console.WriteLine(mib.Describe(Oid.Parse("1.3.6.1.2.1.2.2.1.10.3")));
        Console.WriteLine(mib.Subtree("system"));
        Console.WriteLine(mib.Modules["IF-MIB"]);
        #endregion
    }

    public static async Task CompiledTypesAsync(ISnmpChannel channel)
    {
        #region typed-mibs-compiled-types
        IReadOnlyDictionary<int, IfMib.IfEntry> rows = await channel.TableAsync(IfMib.IfTable);   // keyed by ifIndex
        foreach (IfMib.IfEntry row in rows.Values)
            Console.WriteLine($"{row.IfDescr}: {row.IfInOctets} octets in, {row.IfOperStatus}");
        #endregion
    }

    #region typed-mibs-bound-type
    public sealed record Uplink(string Name, ulong InOctets) : IMibRowBound<Uplink>
    {
        public static string Table => "ifTable";

        public static Uplink Bind(SnmpRow row) => new(row.Get<string>("ifDescr"), row.Get<ulong>("ifInOctets"));
    }
    #endregion

    public static async Task BoundTypeAsync(ISnmpChannel channel)
    {
        #region typed-mibs-bound-type-read
        IReadOnlyList<Uplink> uplinks = await channel.TableAsync<Uplink>();
        SnmpTable shaped = await channel.TableAsync("ifTable");            // the same rows, untyped
        #endregion
    }

    [ConfigurationExample("typed-mibs-import-configuration")]
    public static FathomConfiguration ImportConfiguration()
    {
        #region typed-mibs-import-configuration
        FathomConfiguration configuration = new FathomConfiguration()
            .WithMibs(mibs =>
            {
                mibs.Directories.Add("/etc/fathom/mibs");
                mibs.Modules.Add("/etc/fathom/mibs/ACME-FANS-MIB.mib");
                mibs.Follow = true;
            });
        #endregion
        return configuration;
    }

    public static IServiceCollection ImportInServices()
    {
        #region typed-mibs-import-services
        IServiceCollection services = new ServiceCollection();
        services.AddSnmpMib(mib => mib.With(MibDirectoryLoader.Load("/etc/fathom/mibs", mib)));   // or AddMibDirectory / AddMibModuleFile / AddMibModule
        #endregion
        return services;
    }

    public static SnmpMib ImportWithDiagnostics()
    {
        #region typed-mibs-import-diagnostics
        MibImportResult result = MibDirectoryLoader.LoadWithDiagnostics("./vendor-mibs", SnmpMib.Default);
        foreach (SmiDiagnostic diagnostic in result.Diagnostics) Console.WriteLine(diagnostic);
        SnmpMib extended = SnmpMib.Default.With(result);
        #endregion
        return extended;
    }

    [ConfigurationExample("typed-mibs-compile-configuration")]
    public static FathomConfiguration CompileConfiguration()
    {
        #region typed-mibs-compile-configuration
        FathomConfiguration configuration = new FathomConfiguration()
            .WithMibs(mibs => mibs.Modules.Add("/etc/fathom/mibs/ACME-FANS-MIB.mib"));
        #endregion
        return configuration;
    }

    public static async Task<MibModuleTypes> CompileAtRunTimeAsync(FathomConfiguration configuration)
    {
        #region typed-mibs-compile-at-run-time
        await using FathomContext context = FathomContext.From(configuration, services => services.AddSnmpMibCompiler());
        MibTypes types = context.Services.GetRequiredService<MibTypes>();
        MibModuleTypes fans = types["ACME-FANS-MIB"];          // the class Fathom.Mibs.AcmeFansMib, its tables and its Snapshot
        #endregion
        return fans;
    }

    [ConfigurationExample("typed-mibs-trusted-keys")]
    public static FathomConfiguration TrustedKeys()
    {
        #region typed-mibs-trusted-keys
        FathomConfiguration configuration = new FathomConfiguration()
            .WithMibs(mibs =>
            {
                mibs.Assemblies.Add("/opt/acme/mibs/acme");
                mibs.TrustedKeys.Add("""
                    -----BEGIN PUBLIC KEY-----
                    MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE8WvkFZMI2/5kbrbupJEBTDkX0rRy
                    wDy+zZsLhbQIX9ww3lOc6HUR7IgvPvYYo5UR96zrRjGaEHlDlLB38ZSCpQ==
                    -----END PUBLIC KEY-----
                    """);
            });
        #endregion
        return configuration;
    }
}
