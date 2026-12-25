// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>L1: one rendering rule for a value.</b> A value reads the way its object's MIB definition says — the
/// DISPLAY-HINT of its textual convention, the label of an enumeration, the name of an OID — and every
/// surface (a sample's text, the module's views, the CLI) asks the one method that knows the rule, so a MAC
/// address cannot read as <c>00:1a:…</c> in a table and <c>0x001A…</c> one command over.
/// </summary>
public class ValueRenderingTests
{
    private static readonly SnmpMib Mib = SnmpMib.Default;

    private static readonly byte[] Stamp = [0x07, 0xEA, 0x09, 0x0E, 0x0D, 0x1E, 0x00, 0x00, (byte)'+', 0x02, 0x00];

    [Fact]
    public void A_date_and_time_renders_by_its_textual_convention()
        => Assert.Equal("2026-9-14,13:30:0.0,+2:0", Mib.Format(SnmpValue.OctetString(Stamp), Mib["hrSystemDate"]));

    [Fact]
    public void A_physical_address_renders_by_its_textual_convention()
        => Assert.Equal("00:1A:2B:3C:4D:5E", Mib.Format(SnmpValue.OctetString([0x00, 0x1A, 0x2B, 0x3C, 0x4D, 0x5E]), Mib["ifPhysAddress"]));

    [Fact]
    public void An_enumerated_integer_renders_as_its_label()
        => Assert.Equal("down", Mib.Format(SnmpValue.Integer(2), Mib["ifAdminStatus"]));

    [Fact]
    public void A_number_the_enumeration_does_not_name_renders_as_the_number()
        => Assert.Equal("9", Mib.Format(SnmpValue.Integer(9), Mib["ifAdminStatus"]));

    /// <summary>An InetAddress has no DISPLAY-HINT (RFC 4001 §3): it reads as the address or the name its octets are, and what was written reads back.</summary>
    [Theory]
    [InlineData("0A280009", "10.40.0.9")]
    [InlineData("FE80000000000000000000000000000100000004", "fe80::1%4")]
    [InlineData("73772D312E6578616D706C65", "sw-1.example")]
    public void An_InetAddress_renders_as_the_address_it_is_and_parses_back(string octets, string text)
    {
        SnmpValue value = SnmpValue.OctetString(Convert.FromHexString(octets));

        Assert.Equal(text, Mib.Format(value, Mib["ipNetToPhysicalNetAddress"]));
        Assert.Equal(value, Mib.Parse(text, Mib["ipNetToPhysicalNetAddress"]));
    }

    [Fact]
    public void An_empty_InetAddress_renders_as_nothing()
        => Assert.Equal("", Mib.Format(SnmpValue.OctetString([]), Mib["ipNetToPhysicalNetAddress"]));

    /// <summary>Net-SNMP prints <c>hrStorageRam</c> for <c>hrStorageType</c>; a position the MIB names reads as the name.</summary>
    [Fact]
    public void An_object_identifier_value_renders_as_the_name_the_mib_gives_it()
        => Assert.Equal("hrStorageRam", Mib.Format(SnmpValue.ObjectIdentifier(Oid.Parse("1.3.6.1.2.1.25.2.1.2")), Mib["hrStorageType"]));

    [Fact]
    public void An_object_identifier_no_module_claims_stays_dotted()
        => Assert.Equal("1.2.3.4", Mib.Format(SnmpValue.ObjectIdentifier(Oid.Parse("1.2.3.4")), definition: null));

    [Fact]
    public void A_sample_renders_through_the_mib_that_names_it()
    {
        SnmpVariableSample sample = new SnmpVariableSample(Oid.Parse("1.3.6.1.2.1.25.2.3.1.2.1"), SnmpValue.ObjectIdentifier(Oid.Parse("1.3.6.1.2.1.25.2.1.2")), DateTimeOffset.UnixEpoch)
            .Deserialized(Mib);

        Assert.Equal("hrStorageRam", Mib.Format(sample));
    }

    [Fact]
    public void A_sample_prints_an_enumeration_by_its_label()
    {
        SnmpVariableSample sample = new SnmpVariableSample(Oid.Parse("1.3.6.1.2.1.2.2.1.7.1"), SnmpValue.Integer(2), DateTimeOffset.UnixEpoch)
            .Deserialized(Mib);

        Assert.Equal("ifAdminStatus.1 = down", sample.ToString());
    }

    /// <summary><c>G</c> is the general format every <see cref="IFormattable"/> accepts: the sample's own rendering, never raw octets.</summary>
    [Fact]
    public void A_sample_in_the_general_format_prints_no_control_characters()
    {
        SnmpVariableSample sample = new SnmpVariableSample(Oid.Parse("1.3.6.1.2.1.2.2.1.6.1"), SnmpValue.OctetString([0x00, 0x1A, 0x02]), DateTimeOffset.UnixEpoch)
            .Deserialized(Mib);

        string general = sample.ToString("G", null);

        Assert.Equal("ifPhysAddress.1 = 00:1A:02", general);
        Assert.DoesNotContain(general, char.IsControl);
    }

    /// <summary>
    /// <c>sysUpTime.0</c> is also registered as <c>sysUpTimeInstance</c> (DISMAN-EVENT-MIB), a bare OBJECT
    /// IDENTIFIER with no syntax. The name stays the MIB's own; the definition is the object type it is an
    /// instance of, so the value carries TimeTicks as an operator expects.
    /// </summary>
    [Fact]
    public void An_instance_registered_by_name_is_defined_by_the_object_type_above_it()
    {
        SnmpVariableSample sample = new SnmpVariableSample(Oid.Parse("1.3.6.1.2.1.1.3.0"), SnmpValue.TimeTicks(4200), DateTimeOffset.UnixEpoch)
            .Deserialized(Mib);

        Assert.Equal("sysUpTimeInstance", sample.Object.Name);
        Assert.Equal("sysUpTime", sample.Definition?.Name);
        Assert.Equal(SmiType.TimeTicks, sample.Definition?.Syntax);
    }

    /// <summary>
    /// <b>L2.</b> A sample serialises with its value as it reads: a serializer that walks public properties —
    /// System.Text.Json, PowerShell's ConvertTo-Json — finds <see cref="SnmpVariableSample.Text"/>, the value as its
    /// definition renders it, beside the value itself, which System.Text.Json writes as its type and payload.
    /// </summary>
    [Fact]
    public void A_sample_serialises_its_rendered_value_beside_its_type()
    {
        SnmpVariableSample sample = new SnmpVariableSample(Oid.Parse("1.3.6.1.2.1.2.2.1.6.1"), SnmpValue.OctetString([0x00, 0x1A, 0x2B, 0x3C, 0x4D, 0x5E]), DateTimeOffset.UnixEpoch)
            .Deserialized(Mib);

        System.Text.Json.Nodes.JsonNode json = System.Text.Json.Nodes.JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(sample))!;

        Assert.Equal("00:1A:2B:3C:4D:5E", (string?)json["Text"]);
        Assert.Equal("OctetString", (string?)json["Value"]?["type"]);                       // and the value itself is whole: its type and its octets
        Assert.Equal("0x001A2B3C4D5E", (string?)json["Value"]?["value"]);
    }

    [Fact]
    public void A_sample_text_is_its_value_as_its_definition_renders_it()
        => Assert.Equal("down", new SnmpVariableSample(Oid.Parse("1.3.6.1.2.1.2.2.1.7.1"), SnmpValue.Integer(2), DateTimeOffset.UnixEpoch).Deserialized(Mib).Text);

    // ── L5: the inverse — text a caller writes, as the value the object takes ─────────────────────────

    [Theory]
    [InlineData("down", 2)]
    [InlineData("2", 2)]
    [InlineData("testing", 3)]
    public void An_enumeration_takes_its_label_or_its_number(string text, long expected)
        => Assert.Equal(SnmpValue.Integer(expected), Mib.Parse(text, Mib["ifAdminStatus"]));

    [Fact]
    public void A_word_the_enumeration_does_not_name_is_refused_naming_the_labels()
    {
        FormatException refused = Assert.Throws<FormatException>(() => Mib.Parse("sideways", Mib["ifAdminStatus"]));

        Assert.Contains("up(1), down(2), testing(3)", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>An empty DisplayString is a value: writing it is how a field is cleared.</summary>
    [Fact]
    public void An_empty_string_is_an_empty_octet_string()
        => Assert.Equal(0, Mib.Parse("", Mib["sysLocation"]).AsBytes().Length);

    [Fact]
    public void An_object_identifier_takes_a_name_the_mib_resolves()
        => Assert.Equal(Oid.Parse("1.3.6.1.2.1.25.2.1.2"), Mib.Parse("hrStorageRam", Mib["hrStorageType"]).AsOid());

    [Fact]
    public void Text_with_no_definition_encodes_as_an_octet_string()
        => Assert.Equal(SmiType.OctetString, Mib.Parse("x", definition: null).Type);
}
