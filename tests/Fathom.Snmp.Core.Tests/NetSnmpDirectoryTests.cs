// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>net-snmp's MIB directories, when asked for.</b> <c>Mibs:NetSnmpDirectories</c> adds the folders <c>snmpwalk</c>
/// searches -- <c>MIBDIRS</c>, else the standard ones -- so a machine whose MIBs are already installed for net-snmp
/// does not have to list them again. Off unless said; only folders that exist.
/// </summary>
public sealed class NetSnmpDirectoryTests
{
    private const string Mib = """
        NETSNMP-DIR-MIB DEFINITIONS ::= BEGIN
        IMPORTS MODULE-IDENTITY, OBJECT-TYPE, Integer32, enterprises FROM SNMPv2-SMI;

        netSnmpDirMIB MODULE-IDENTITY
            LAST-UPDATED "202601010000Z"
            ORGANIZATION "Acme"
            CONTACT-INFO "noc@example.invalid"
            DESCRIPTION  "Installed where net-snmp looks."
            ::= { enterprises 9997 }

        netSnmpDirValue OBJECT-TYPE
            SYNTAX      Integer32
            MAX-ACCESS  read-only
            STATUS      current
            DESCRIPTION "A value."
            ::= { netSnmpDirMIB 1 }
        END
        """;

    [Fact]
    public void MIBDIRS_replaces_the_defaults_and_a_leading_plus_adds_to_them_and_only_folders_that_exist_count()
    {
        string first = Directory.CreateTempSubdirectory("fathom-mibdirs-a-").FullName;
        string second = Directory.CreateTempSubdirectory("fathom-mibdirs-b-").FullName;
        string missing = Path.Combine(first, "not-here");
        string said = string.Join(Path.PathSeparator, first, missing, second);

        IReadOnlyList<string> replaced = MibDirectoryLoader.NetSnmpDirectories(name => name == "MIBDIRS" ? said : null);
        IReadOnlyList<string> added = MibDirectoryLoader.NetSnmpDirectories(name => name == "MIBDIRS" ? "+" + said : null);
        IReadOnlyList<string> defaults = MibDirectoryLoader.NetSnmpDirectories(_ => null);

        Assert.Equal([Path.GetFullPath(first), Path.GetFullPath(second)], replaced);
        Assert.Equal([.. defaults, Path.GetFullPath(first), Path.GetFullPath(second)], added);
        Assert.All(defaults, folder => Assert.True(Directory.Exists(folder)));
    }

    [Fact]
    public void Off_the_searched_directories_are_the_configured_ones()
    {
        var mibs = new SnmpMibOptions();
        mibs.Directories.Add("./vendor-mibs");

        Assert.Equal(["./vendor-mibs"], mibs.Searched());
    }

    [Fact]
    public void On_a_name_defined_only_in_a_net_snmp_directory_resolves()
    {
        string folder = Directory.CreateTempSubdirectory("fathom-mibdirs-on-").FullName;
        File.WriteAllText(Path.Combine(folder, "NETSNMP-DIR-MIB.txt"), Mib);
        string? before = Environment.GetEnvironmentVariable("MIBDIRS");
        Environment.SetEnvironmentVariable("MIBDIRS", folder);                                     // read only where the switch is on
        try
        {
            using FathomContext on = FathomContext.From(new FathomConfiguration().WithMibs(mibs => mibs.NetSnmpDirectories = true));
            using FathomContext off = FathomContext.From(new FathomConfiguration().WithMibs(mibs => mibs.Follow = false));

            Assert.True(on.Mib.TryResolve("netSnmpDirValue", out Snmp.Oid oid));
            Assert.Equal("1.3.6.1.4.1.9997.1", oid.ToString());
            Assert.False(off.Mib.TryResolve("netSnmpDirValue", out _));
        }
        finally
        {
            Environment.SetEnvironmentVariable("MIBDIRS", before);
        }
    }
}
