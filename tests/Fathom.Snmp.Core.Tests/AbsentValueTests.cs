// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>Absent is not zero.</b> An agent answers an object it does not hold with an exception value
/// (<c>noSuchObject</c>, <c>noSuchInstance</c>, <c>endOfMibView</c>, RFC 3416 §4.2.1), and <c>Get&lt;T&gt;</c> read
/// it as a value: <c>0</c> for a counter, <c>TimeSpan.Zero</c> for an uptime, the text <c>"noSuchInstance"</c> for a
/// string -- and <c>TryGet&lt;T&gt;</c> said it had found one. That is the path the README and the tutorial teach, so
/// the first port a device did not have read as a port that had carried nothing.
/// </summary>
public sealed class AbsentValueTests
{
    private static SnmpVariableSet Answered() => SnmpVariableSet.From(
    [
        new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1"u8.ToArray())),
        new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.10.99"), SnmpValue.Exception(SmiType.NoSuchInstance)),
        new Varbind(Oid.Parse("1.3.6.1.2.1.1.9.0"), SnmpValue.Exception(SmiType.NoSuchObject)),
    ], SnmpMib.Default);

    [Fact]
    public void Get_of_what_the_agent_does_not_hold_says_so_naming_the_object()
    {
        SnmpNoSuchObjectException absent = Assert.Throws<SnmpNoSuchObjectException>(() => Answered().Get<uint>("ifInOctets.99"));

        Assert.Equal(Oid.Parse("1.3.6.1.2.1.2.2.1.10.99"), absent.Object);
        Assert.Equal(SmiType.NoSuchInstance, absent.Kind);
        Assert.Contains("ifInOctets.99", absent.Message, StringComparison.Ordinal);
        Assert.Throws<SnmpNoSuchObjectException>(() => Answered().Get<string>("1.3.6.1.2.1.1.9.0"));
    }

    [Fact]
    public void TryGet_of_what_the_agent_does_not_hold_finds_nothing()
    {
        SnmpVariableSet read = Answered();

        Assert.False(read.TryGet("ifInOctets.99", out uint _));
        Assert.False(read.TryGet("1.3.6.1.2.1.1.9.0", out string? _));
        Assert.True(read.TryGet("sysName.0", out string? name));
        Assert.Equal("core-1", name);
    }

    /// <summary>The value itself is still there for a caller who asks what the agent said: absence is a fact, not a gap.</summary>
    [Fact]
    public void The_exception_value_is_still_read_as_itself()
    {
        Assert.True(Answered()["ifInOctets.99"].IsException);
        Assert.True(Answered().TryGetValue("ifInOctets.99", out SnmpValue value) && value.Type is SmiType.NoSuchInstance);
    }
}
