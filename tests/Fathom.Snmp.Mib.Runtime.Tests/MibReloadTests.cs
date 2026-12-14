// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Fathom.Mib.Runtime.Tests;

/// <summary>
/// <b>Types follow the section, as names do.</b> A module added to a running context's <c>Mibs</c>, or a MIB file edited
/// beneath it, is compiled and swapped in: the next reader gets the new set, with no new context.
/// </summary>
[Collection(MibCaches.Collection)]
public sealed class MibReloadTests
{
    private const string Mib = """
        RELOAD-MIB DEFINITIONS ::= BEGIN
        IMPORTS MODULE-IDENTITY, OBJECT-TYPE, Integer32, enterprises FROM SNMPv2-SMI;

        reloadMIB MODULE-IDENTITY
            LAST-UPDATED "202601010000Z"
            ORGANIZATION "Acme"
            CONTACT-INFO "noc@example.invalid"
            DESCRIPTION  "Edited while a context runs."
            ::= { enterprises 9996 }

        reloadTemperature OBJECT-TYPE
            SYNTAX      Integer32
            UNITS       "celsius"
            MAX-ACCESS  read-only
            STATUS      current
            DESCRIPTION "How warm it is."
            ::= { reloadMIB 1 }
        END
        """;

    private static string Write()
    {
        string path = Path.Combine(Directory.CreateTempSubdirectory("fathom-mib-reload-").FullName, "RELOAD-MIB.mib");
        File.WriteAllText(path, Mib);
        return path;
    }

    private static string? UnitsOfTemperature(MibTypes types)
        => types.TryGetValue("RELOAD-MIB", out MibModuleTypes? module)
            ? ((System.Reflection.PropertyInfo)module.Class.GetMember("ReloadTemperature").Single()).GetValue(null) is MibObject scalar ? scalar.Units : null
            : null;

    [Fact]
    public async Task A_module_added_to_a_running_context_becomes_types_without_a_new_context()
    {
        string source = Write();
        using FathomContext context = FathomContext.From(new FathomConfiguration(), services => services.AddSnmpMibCompiler());
        MibTypesSource types = context.Services.GetRequiredService<MibTypesSource>();
        Assert.False(types.Current.ContainsKey("RELOAD-MIB"));

        context.Set("Mibs:Modules:0", source);

        Assert.True(await Eventually.TrueAsync(() => types.Current.ContainsKey("RELOAD-MIB")), string.Join(", ", types.Current.Keys));
        Assert.Equal(1, types.Generation);
        Assert.Same(types.Current, context.Services.GetRequiredService<MibTypes>());           // a resolved set is the current one
    }

    [Fact]
    public async Task An_edited_mib_file_is_compiled_again_and_its_types_swapped_in()
    {
        string source = Write();
        using FathomContext context = FathomContext.From(
            new FathomConfiguration().WithMibs(mibs => { mibs.Modules.Add(source); mibs.Settle = TimeSpan.FromMilliseconds(100); }),
            services => services.AddSnmpMibCompiler());
        MibTypesSource types = context.Services.GetRequiredService<MibTypesSource>();
        MibTypes before = types.Current;
        _ = context.Mib;                                                                          // the corpus follows its files once it has been read
        Assert.Equal("celsius", UnitsOfTemperature(before));

        File.WriteAllText(source, Mib.Replace("\"celsius\"", "\"kelvin\"", StringComparison.Ordinal));

        Assert.True(await Eventually.TrueAsync(() => UnitsOfTemperature(types.Current) == "kelvin"), $"units: {UnitsOfTemperature(types.Current)}, generation {types.Generation}");
        Assert.NotSame(before, types.Current);
    }

    /// <summary><b>2017.</b> A set that cannot be composed again -- here an assembly entry this process cannot read -- leaves the working set in place, and says so.</summary>
    [Fact]
    public async Task A_set_that_cannot_be_composed_again_leaves_the_working_one_and_is_logged()
    {
        string source = Write();
        using FathomContext context = FathomContext.From(
            new FathomConfiguration().WithMibs(mibs => mibs.Modules.Add(source)),
            services => services.AddSnmpMibCompiler().AddFakeLogging());
        MibTypesSource types = context.Services.GetRequiredService<MibTypesSource>();
        MibTypes working = types.Current;
        string unreadable = Directory.CreateTempSubdirectory("fathom-mib-unreadable-").FullName;
        string manifest = Path.Combine(unreadable, MibAssemblyStore.ManifestFile);
        File.WriteAllText(manifest, "{}");
        Microsoft.Extensions.Logging.Testing.FakeLogCollector log = context.Services.GetRequiredService<Microsoft.Extensions.Logging.Testing.FakeLogCollector>();

        // Held open exclusively, so reading it fails as a manifest on a share another process holds would.
        using (new FileStream(manifest, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            context.Set("Mibs:Assemblies:0", unreadable);
            Assert.True(await Eventually.TrueAsync(() => log.GetSnapshot().Any(record => record.Id.Id == 2017)), string.Join(" | ", log.GetSnapshot().Select(r => $"{r.Id.Id} {r.Message}")));
        }

        Assert.Same(working, types.Current);
        Assert.Equal(0, types.Generation);
        Assert.True(types.Current.ContainsKey("RELOAD-MIB"));
    }
}
