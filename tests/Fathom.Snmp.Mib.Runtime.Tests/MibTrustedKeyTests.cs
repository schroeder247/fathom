// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Xunit;

namespace Fathom.Mib.Runtime.Tests;

/// <summary>
/// <b>A MIB assembly built once and shipped.</b> CI (or a vendor) builds it with its own key; a machine that names the
/// folder in <c>Mibs:Assemblies</c> and the key's public half in <c>Mibs:TrustedKeys</c> loads it without the MIB text
/// or a compiler. The signer vouches for the source; the assembly's own hash still has to hold.
/// </summary>
[Collection(MibCaches.Collection)]
public sealed class MibTrustedKeyTests
{
    private const string Mib = """
        SHIPPED-MIB DEFINITIONS ::= BEGIN
        IMPORTS MODULE-IDENTITY, OBJECT-TYPE, Integer32, enterprises FROM SNMPv2-SMI;

        shippedMIB MODULE-IDENTITY
            LAST-UPDATED "202601010000Z"
            ORGANIZATION "Acme Networks"
            CONTACT-INFO "noc@example.invalid"
            DESCRIPTION  "Built by CI, shipped as an assembly."
            ::= { enterprises 9998 }

        shippedValue OBJECT-TYPE
            SYNTAX      Integer32
            MAX-ACCESS  read-only
            STATUS      current
            DESCRIPTION "A value."
            ::= { shippedMIB 1 }
        END
        """;

    // Built in one folder from MIB text in another, which is then deleted: the machine that loads it has no MIB text.
    private static (string Output, string PublicPem) Shipped(ECDsa key)
    {
        string source = Path.Combine(Directory.CreateTempSubdirectory("fathom-ci-src-").FullName, "SHIPPED-MIB.mib");
        File.WriteAllText(source, Mib);
        string output = Directory.CreateTempSubdirectory("fathom-ci-out-").FullName;
        MibAssemblyCompiler.Build(source, output, key);
        Directory.Delete(Path.GetDirectoryName(source)!, recursive: true);
        return (output, key.ExportSubjectPublicKeyInfoPem());
    }

    private static (MibTypes Types, FakeLogCollector Log) Compose(string output, params string[] trusted)
    {
        var provider = new FakeLoggerProvider();
        using var loggers = new LoggerFactory([provider]);
        var mibs = new SnmpMibOptions();
        mibs.Assemblies.Add(output);
        foreach (string key in trusted) mibs.TrustedKeys.Add(key);
        return (MibTypes.Compose(mibs, compiler: null, loggers.CreateLogger("Fathom.Mib")), provider.Collector);
    }

    [Fact]
    public void An_assembly_built_with_a_trusted_key_loads_where_its_mib_text_is_not()
    {
        using var ci = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        (string output, string publicPem) = Shipped(ci);

        (MibTypes types, _) = Compose(output, publicPem);
        using (types)
        {
            Assert.True(types.ContainsKey("SHIPPED-MIB"), string.Join(", ", types.Keys));
        }
    }

    [Fact]
    public void A_trusted_key_can_be_a_file_and_without_it_the_assembly_is_refused()
    {
        using var ci = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        (string output, string publicPem) = Shipped(ci);
        string keyFile = Path.Combine(Directory.CreateTempSubdirectory("fathom-ci-key-").FullName, "ci.pub.pem");
        File.WriteAllText(keyFile, publicPem);

        (MibTypes fromFile, _) = Compose(output, keyFile);
        (MibTypes untrusted, FakeLogCollector log) = Compose(output);
        using (fromFile)
        using (untrusted)
        {
            Assert.True(fromFile.ContainsKey("SHIPPED-MIB"));
            Assert.False(untrusted.ContainsKey("SHIPPED-MIB"));
            Assert.Contains(log.GetSnapshot(), record => record.Id.Id == 2012 && record.Message.Contains("trusted key", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void A_tampered_assembly_is_refused_even_under_a_trusted_key()
    {
        using var ci = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        (string output, string publicPem) = Shipped(ci);
        File.AppendAllText(Directory.GetFiles(output, "*.dll").Single(), "planted");

        (MibTypes types, FakeLogCollector log) = Compose(output, publicPem);
        using (types)
        {
            Assert.False(types.ContainsKey("SHIPPED-MIB"));
            Assert.Contains(log.GetSnapshot(), record => record.Id.Id == 2012 && record.Message.Contains("does not hash", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void A_trusted_key_that_is_not_a_key_fails_the_configuration_naming_it()
    {
        var configuration = new FathomConfiguration().WithMibs(mibs => mibs.TrustedKeys.Add("not a key"));

        InvalidOperationException failed = Assert.Throws<InvalidOperationException>(() => FathomContext.From(configuration));

        Assert.Contains("Fathom:Mibs:TrustedKeys:0", failed.Message, StringComparison.Ordinal);
        Assert.Contains("neither a PEM public key nor a file that exists", failed.Message, StringComparison.Ordinal);
    }
}
