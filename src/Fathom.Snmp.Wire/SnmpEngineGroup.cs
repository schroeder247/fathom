// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
namespace Fathom.Snmp;

/// <summary>
/// The snmpEngine group (RFC 3411 §5, <c>snmpEngine = 1.3.6.1.6.3.10.2.1</c>): an engine's ID, its boots and time, and
/// the largest message it accepts, one instance OID each. The engine that answers serves them; RFC 5343's context
/// engine discovery is a GET of <see cref="EngineId"/>.
/// </summary>
public static class SnmpEngineGroup
{
    /// <summary>snmpEngineID.0: the engine's administratively unique identifier.</summary>
    public static readonly Oid EngineId = Oid.Parse("1.3.6.1.6.3.10.2.1.1.0");
    /// <summary>snmpEngineBoots.0: how many times the engine has started since its ID was assigned.</summary>
    public static readonly Oid EngineBoots = Oid.Parse("1.3.6.1.6.3.10.2.1.2.0");
    /// <summary>snmpEngineTime.0: the seconds since the engine's boots count last moved.</summary>
    public static readonly Oid EngineTime = Oid.Parse("1.3.6.1.6.3.10.2.1.3.0");
    /// <summary>snmpEngineMaxMessageSize.0: the largest message the engine can send or receive.</summary>
    public static readonly Oid EngineMaxMessageSize = Oid.Parse("1.3.6.1.6.3.10.2.1.4.0");

    /// <summary>The largest message a UDP engine takes: what an IPv4 datagram holds (RFC 3411's <c>maxSize</c> range ends there).</summary>
    public const int UdpMaxMessageSize = 65507;

    /// <summary>
    /// The value <paramref name="oid"/> has at an engine of this <paramref name="identity"/> taking messages up to
    /// <paramref name="maxMessageSize"/> octets, or <see langword="false"/> for an OID outside the group.
    /// </summary>
    /// <param name="oid">The instance asked for.</param>
    /// <param name="identity">The engine's ID, boots and clock.</param>
    /// <param name="maxMessageSize">snmpEngineMaxMessageSize: the largest message the engine accepts.</param>
    /// <param name="value">The instance's value, when the group has it.</param>
    public static bool TryGetValue(Oid oid, SnmpEngineIdentity identity, int maxMessageSize, out SnmpValue value)
    {
        ArgumentNullException.ThrowIfNull(identity);
        return TryGetValue(oid, identity, identity.ReadClock(), maxMessageSize, out value);
    }

    internal static bool TryGetValue(Oid oid, SnmpEngineIdentity identity, (int Boots, int Time) clock, int maxMessageSize, out SnmpValue value)
    {
        if (oid == EngineId) value = SnmpValue.OctetString(identity.EngineId.ToArray());
        else if (oid == EngineBoots) value = SnmpValue.Integer(clock.Boots);
        else if (oid == EngineTime) value = SnmpValue.Integer(clock.Time);
        else if (oid == EngineMaxMessageSize) value = SnmpValue.Integer(maxMessageSize);
        else
        {
            value = default;
            return false;
        }

        return true;
    }
}
