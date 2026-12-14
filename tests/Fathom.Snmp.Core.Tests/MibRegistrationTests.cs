// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Fathom.Tests;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>The MIB is an ambient DI service.</b> It is registered once and everything that names an object
/// resolves through it — a builder is never handed a provider, and no call site says <c>WithMib(mib)</c>.
/// </summary>
public class MibRegistrationTests
{
    private const string AcmeMib = """
    ACME-MIB DEFINITIONS ::= BEGIN
    acmeMIB  OBJECT IDENTIFIER ::= { enterprises 9999 }
    acmeFans OBJECT IDENTIFIER ::= { acmeMIB 2 }
    acmeFanRpm OBJECT-TYPE
        SYNTAX Gauge32
        MAX-ACCESS read-write
        STATUS current
        DESCRIPTION "Fan speed."
        ::= { acmeFans 1 }
    END
    """;

    [Fact]
    public void Add_snmp_mib_registers_the_standard_corpus()
    {
        using ServiceProvider services = new ServiceCollection().AddSnmpMib().BuildValidated();

        SnmpMib mib = services.GetRequiredService<SnmpMib>();

        Assert.True(mib.TryResolve("sysDescr", out _));
        Assert.Same(mib, services.GetRequiredService<SnmpMib>());          // one corpus per process
    }

    /// <summary>Verbs compose: each adds to what the last one built, in registration order.</summary>
    [Fact]
    public void Add_mib_module_composes_onto_the_corpus()
    {
        using ServiceProvider services = new ServiceCollection()
            .AddMibModule("ACME-MIB", AcmeMib)
            .BuildValidated();

        SnmpMib mib = services.GetRequiredService<SnmpMib>();

        Assert.Equal(Oid.Parse("1.3.6.1.4.1.9999.2.1"), mib.Reference("acmeFanRpm").Oid);
        Assert.True(mib.TryResolve("sysDescr", out _));
    }

    [Fact]
    public void Add_mib_directory_loads_every_module_in_it()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"fathom-mibs-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "ACME-MIB.txt"), AcmeMib);

            using ServiceProvider services = new ServiceCollection()
                .AddMibDirectory(directory)
                .BuildValidated();

            Assert.Equal(Oid.Parse("1.3.6.1.4.1.9999.2.1"),
                services.GetRequiredService<SnmpMib>().Reference("acmeFanRpm").Oid);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Several_verbs_compose_in_registration_order()
    {
        using ServiceProvider services = new ServiceCollection()
            .AddSnmpMib()
            .AddMibModule("ACME-MIB", AcmeMib)
            .AddSnmpMib(mib => mib.With([new MibNode
            {
                Name = "beta",
                Oid = Oid.Parse("1.3.6.1.4.1.8888.1"),
                Module = "BETA-MIB",
            }]))
            .BuildValidated();

        SnmpMib mib = services.GetRequiredService<SnmpMib>();

        Assert.True(mib.TryResolve("sysDescr", out _));
        Assert.True(mib.TryResolve("acmeFanRpm", out _));
        Assert.True(mib.TryResolve("beta", out _));
    }

    /// <summary>
    /// The tree resolves through whatever the container holds — a vendor name in a config file works because
    /// the MIB is ambient, not because the binder was handed one.
    /// </summary>
    [Fact]
    public async Task A_configured_tree_names_objects_through_the_registered_mib()
    {
        ServiceProvider services = new ServiceCollection()
            .AddMibModule("ACME-MIB", AcmeMib)
            .AddFathom(new ConfigurationBuilder().AddInMemoryCollection(
            [
                new("Fathom:Environments:lab:Targets:0:Address", "10.0.0.1"),
                new("Fathom:Environments:lab:Targets:0:Name", "core-1"),
                new("Fathom:Environments:lab:Targets:0:Variables:0:OidPrefix", "acmeFans"),
            ]).Build().GetSection("Fathom"))
            .BuildValidated();

        await using (services)
        {
            FathomEnvironments environment = services.GetRequiredService<FathomEnvironments>();
            var branch = (SnmpVariableScope)environment.Targets["core-1"].Children[0];

            Assert.Equal(Oid.Parse("1.3.6.1.4.1.9999.2"), branch.Branch.Oid);
        }
    }
}

/// <summary>
/// <c>AddFathom</c>'s own MIB delegate is one composition step among the rest. Registering it directly would
/// have meant whichever verb came first won and the others were dropped silently — the same corpus resolving
/// differently depending on the order someone happened to write the chain in.
/// </summary>
public class MibCompositionOrderTests
{
    private static MibNode Node(string name, string oid) =>
        new() { Name = name, Oid = Fathom.Snmp.Oid.Parse(oid), Module = "TEST-MIB" };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Add_fathom_composes_with_the_mib_verbs_in_either_order(bool mibFirst)
    {
        var services = new ServiceCollection();

        if (mibFirst) services.AddSnmpMib(m => m.With([Node("early", "1.3.6.1.4.1.1.1")]));

        services.AddFathom(
            new ConfigurationBuilder().AddInMemoryCollection([]).Build().GetSection("Fathom"),
            m => m.With([Node("fromAddSnmp", "1.3.6.1.4.1.2.1")]));

        if (!mibFirst) services.AddSnmpMib(m => m.With([Node("late", "1.3.6.1.4.1.3.1")]));

        ServiceProvider provider = services.BuildValidated();
        await using (provider)
        {
            SnmpMib mib = provider.GetRequiredService<SnmpMib>();

            Assert.True(mib.TryResolve("fromAddSnmp", out _), "AddFathom's own MIB delegate was dropped");
            Assert.True(mib.TryResolve(mibFirst ? "early" : "late", out _));
            Assert.True(mib.TryResolve("sysDescr", out _));
        }
    }
}
