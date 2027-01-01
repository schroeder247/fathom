// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using System.Net;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Wire.Tests;

/// <summary>
/// <b>An InetAddress is the octets RFC 4001 §3 says, and what they mean is a view.</b> Four for IPv4, sixteen for
/// IPv6, eight and twenty for either in a zone, a DNS name otherwise; equal by octets, ordered as the INDEX is.
/// </summary>
public sealed class SnmpInetAddressTests
{
    [Theory]
    [InlineData("10.0.0.1", 4, "10.0.0.1", null, null)]
    [InlineData("10.0.0.1%3", 8, "10.0.0.1", 3u, null)]
    [InlineData("fe80::1", 16, "fe80::1", null, null)]
    [InlineData("fe80::1%4", 20, "fe80::1%4", 4u, null)]
    [InlineData("router.example.net", 18, null, null, "router.example.net")]
    [InlineData("", 0, null, null, null)]
    public void Each_type_is_its_octets_and_reads_back_as_its_text(string text, int octets, string? address, uint? zone, string? host)
    {
        SnmpInetAddress parsed = SnmpInetAddress.Parse(text, CultureInfo.InvariantCulture);

        Assert.Equal(octets, parsed.Octets.Length);
        Assert.Equal(address, parsed.Address?.ToString());
        Assert.Equal(zone, parsed.Zone);
        Assert.Equal(host, parsed.Host);
        Assert.Equal(text, parsed.ToString());
        Assert.Equal(parsed, SnmpInetAddress.FromSnmpValue(parsed.ToSnmpValue()));
    }

    [Fact]
    public void The_zone_follows_the_address_in_network_order()
    {
        var zoned = new SnmpInetAddress(IPAddress.Parse("10.0.0.1"), 0x01020304);

        Assert.Equal([10, 0, 0, 1, 1, 2, 3, 4], zoned.Octets.ToArray());
        Assert.Equal(0x01020304u, zoned.Zone);
    }

    /// <summary>An IPAddress converts on its own — an IPv6 ScopeId is the zone — and is the same key the agent's octets are.</summary>
    [Fact]
    public void An_IPAddress_is_the_InetAddress_of_its_octets()
    {
        SnmpInetAddress fromAddress = IPAddress.Parse("fe80::1%4");
        SnmpInetAddress fromWire = SnmpValue.OctetString([0xfe, 0x80, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 4]).As<SnmpInetAddress>();

        Assert.Equal(fromWire, fromAddress);
        Assert.True(fromWire == fromAddress);
        Assert.Equal(fromWire.GetHashCode(), fromAddress.GetHashCode());
        Assert.NotEqual(SnmpInetAddress.Parse("fe80::1%5"), fromAddress);
        Assert.Equal(IPAddress.Parse("fe80::1%4"), (IPAddress)fromAddress);
    }

    [Fact]
    public void A_name_is_no_IPAddress()
    {
        SnmpInetAddress name = SnmpInetAddress.Parse("router");

        Assert.Null(name.Address);
        InvalidCastException refused = Assert.Throws<InvalidCastException>(() => (IPAddress)name);
        Assert.Contains("a DNS name", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>As the INDEX walks them (RFC 2578 §7.7): the length is the first arc, then the octets.</summary>
    [Fact]
    public void Addresses_sort_as_the_index_orders_them()
    {
        SnmpInetAddress[] sorted = [.. new[] { "fe80::1", "10.0.0.2%1", "10.0.0.2", "10.0.0.10", "ab" }.Select(SnmpInetAddress.Parse).Order()];

        Assert.Equal(["ab", "10.0.0.2", "10.0.0.10", "10.0.0.2%1", "fe80::1"], sorted.Select(a => a.ToString()));
        Assert.True(SnmpInetAddress.Parse("10.0.0.2") < SnmpInetAddress.Parse("10.0.0.10"));
    }

    [Fact]
    public void Octets_that_are_neither_address_nor_name_are_written_as_hex()
        => Assert.Equal("00:ff:10", new SnmpInetAddress([0x00, 0xff, 0x10]).ToString());

    [Fact]
    public void Text_that_is_neither_address_nor_name_is_refused()
    {
        Assert.False(SnmpInetAddress.TryParse("not an address", CultureInfo.InvariantCulture, out _));
        Assert.Throws<FormatException>(() => SnmpInetAddress.Parse("a/b"));
    }

    [Fact]
    public void More_than_255_octets_is_no_InetAddress()
        => Assert.Throws<ArgumentException>(() => new SnmpInetAddress(new byte[256]));

    [Fact]
    public void UTF8_is_the_same_text()
    {
        Span<byte> utf8 = stackalloc byte[64];
        SnmpInetAddress address = SnmpInetAddress.Parse("10.0.0.1%3");

        Assert.True(address.TryFormat(utf8, out int written, default, CultureInfo.InvariantCulture));
        Assert.Equal("10.0.0.1%3", System.Text.Encoding.UTF8.GetString(utf8[..written]));
        Assert.Equal(address, SnmpInetAddress.Parse(utf8[..written], CultureInfo.InvariantCulture));
    }

    [Fact]
    public void The_default_is_the_empty_address()
    {
        SnmpInetAddress empty = default;

        Assert.True(empty.IsEmpty);
        Assert.Equal(SnmpInetAddress.Parse(""), empty);
        Assert.Equal("", empty.ToString());
    }

    [Theory]
    [InlineData("core")]
    [InlineData("router01")]
    public void Explicit_dns_type_disambiguates_an_ip_width_name(string name)
    {
        SnmpInetAddress dns = SnmpInetAddress.FromSnmpValue(SnmpValue.OctetString(name), 16);
        Assert.Equal(name, dns.Host);
        Assert.Null(dns.Address);
        Assert.Null(dns.Zone);
        Assert.Equal(name, dns.ToString());
        Assert.Equal(name, SnmpInetAddress.Parse(name).ToString());
    }
}
