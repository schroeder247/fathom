// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Immutable;
using System.Net;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Wire.Tests;

public sealed class SnmpTargetTests
{
    [Fact]
    public void An_ip_endpoint_is_a_snapshot_even_across_record_copies_and_dictionary_lookups()
    {
        var endpoint = new IPEndPoint(IPAddress.Loopback, 1161);
        var target = new SnmpTarget { EndPoint = endpoint };
        var copy = target with { Retries = 0 };
        var byTarget = new Dictionary<SnmpTarget, int> { [target] = 1 };

        endpoint.Port++;
        Assert.IsType<IPEndPoint>(target.EndPoint).Port++;
        copy.ResolvedEndPoint.Port++;

        Assert.Equal("127.0.0.1:1161", target.Name);
        Assert.Equal(target.Name, copy.Name);
        Assert.Equal(1, byTarget[new SnmpTarget { EndPoint = IPEndPoint.Parse("127.0.0.1:1161") }]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_ipv6_zone_is_copied_on_input_and_output(bool named)
    {
        var scoped = new IPEndPoint(IPAddress.Parse("fe80::1%3"), 1161);
        var target = named
            ? new SnmpTarget { EndPoint = new DnsEndPoint("test.example", 1161), Resolved = scoped }
            : new SnmpTarget { EndPoint = scoped };

        scoped.Address.ScopeId = 4;
        scoped.Port++;
        if (named) target.Resolved!.Address.ScopeId = 5;
        Assert.True(target.TryGetResolvedEndPoint(out IPEndPoint? observed));
        observed.Address.ScopeId = 6;
        observed.Port++;

        Assert.Equal(3, target.ResolvedEndPoint.Address.ScopeId);
        Assert.Equal(1161, target.ResolvedEndPoint.Port);
    }

    [Fact]
    public void Only_a_change_of_destination_invalidates_a_resolution()
    {
        var name = new DnsEndPoint("one.example", 161);
        var address = new IPEndPoint(IPAddress.Loopback, 161);
        var target = new SnmpTarget { Resolved = address, EndPoint = name };

        Assert.Equal(address, (target with { Retries = 0 }).Resolved);
        Assert.Equal(address, (target with { EndPoint = new DnsEndPoint(name.Host, 0) }).Resolved);
        Assert.False((target with { EndPoint = new DnsEndPoint(name.Host, 1161) }).TryGetResolvedEndPoint(out _));
        var other = target with { EndPoint = new DnsEndPoint("two.example", 161) };
        Assert.Null(other.Resolved);
        Assert.Throws<InvalidOperationException>(() => other.ResolvedEndPoint);
        Assert.Equal(address, (other with { Resolved = address }).ResolvedEndPoint);
    }

    [Fact]
    public void Tags_always_use_ordinal_keys_for_lookup_equality_and_hashing()
    {
        var target = new SnmpTarget { EndPoint = new IPEndPoint(IPAddress.Loopback, 161) };
        var lower = target with { Tags = target.Tags.Add("site", "east") };
        var upper = target with { Tags = ImmutableDictionary.Create<string, string>(StringComparer.OrdinalIgnoreCase).Add("Site", "east") };
        var same = target with { Tags = target.Tags.Add("Site", "east") };

        Assert.Null(upper.Tag("site"));
        Assert.Equal("east", upper.Tag("Site"));
        Assert.NotEqual(lower, upper);
        Assert.NotEqual(upper, lower);
        Assert.Equal(upper, same);
        Assert.Equal(same.GetHashCode(), upper.GetHashCode());
    }
}
