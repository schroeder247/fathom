// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
namespace Fathom.Asn;

/// <summary>The ASN.1 tag class — the top two bits of the identifier octet.</summary>
public enum AsnClass : byte
{
    /// <summary>Universal (0b00) — INTEGER, OCTET STRING, OID, SEQUENCE, NULL.</summary>
    Universal = 0x00,
    /// <summary>Application (0b01) — the SNMP SMI types (Counter32, TimeTicks, IpAddress…).</summary>
    Application = 0x40,
    /// <summary>Context-specific (0b10) — the SNMP PDU tags and the v2 exception values.</summary>
    Context = 0x80,
    /// <summary>Private (0b11).</summary>
    Private = 0xC0,
}

/// <summary>
/// An ASN.1 identifier octet. SNMP uses only low-tag-number (single-octet) identifiers — tag numbers
/// are all &lt; 31 — so a tag is exactly one byte: <c>class(2) | constructed(1) | number(5)</c>.
/// </summary>
/// <param name="Value">The raw identifier octet.</param>
public readonly record struct AsnTag(byte Value)
{
    /// <summary>The 0x20 constructed bit.</summary>
    public const byte ConstructedBit = 0x20;

    /// <summary>Compose a single-octet tag from its parts.</summary>
    public AsnTag(AsnClass @class, bool constructed, byte number)
        : this((byte)((byte)@class | (constructed ? ConstructedBit : (byte)0) | (number & 0x1F))) { }

    /// <summary>The tag class (top two bits).</summary>
    public AsnClass Class => (AsnClass)(Value & 0xC0);
    /// <summary>Whether the constructed bit is set.</summary>
    public bool IsConstructed => (Value & ConstructedBit) != 0;
    /// <summary>The low-form tag number (bottom five bits).</summary>
    public byte Number => (byte)(Value & 0x1F);

    /// <inheritdoc/>
    public override string ToString() => $"[{Class} {(IsConstructed ? "constructed" : "primitive")} {Number}] 0x{Value:X2}";
}

/// <summary>The ASN.1/SNMP identifier octets Fathom encodes and decodes, as raw bytes.</summary>
public static class AsnIdentifiers
{
    // ---- Universal (RFC-defined) ----
    /// <summary>INTEGER (Universal 2, primitive).</summary>
    public const byte Integer = 0x02;
    /// <summary>OCTET STRING (Universal 4, primitive).</summary>
    public const byte OctetString = 0x04;
    /// <summary>NULL (Universal 5, primitive).</summary>
    public const byte Null = 0x05;
    /// <summary>OBJECT IDENTIFIER (Universal 6, primitive).</summary>
    public const byte ObjectIdentifier = 0x06;
    /// <summary>SEQUENCE / SEQUENCE OF (Universal 16, constructed).</summary>
    public const byte Sequence = 0x30;

    // ---- SNMP SMI application types (RFC 2578) ----
    /// <summary>IpAddress (Application 0, primitive) — a 4-octet OCTET STRING.</summary>
    public const byte IpAddress = 0x40;
    /// <summary>Counter32 (Application 1, primitive).</summary>
    public const byte Counter32 = 0x41;
    /// <summary>Gauge32 / Unsigned32 (Application 2, primitive).</summary>
    public const byte Gauge32 = 0x42;
    /// <summary>TimeTicks (Application 3, primitive).</summary>
    public const byte TimeTicks = 0x43;
    /// <summary>Opaque (Application 4, primitive).</summary>
    public const byte Opaque = 0x44;
    /// <summary>Counter64 (Application 6, primitive).</summary>
    public const byte Counter64 = 0x46;

    // ---- SNMP PDU tags (Context, constructed) ----
    /// <summary>GetRequest-PDU (Context 0).</summary>
    public const byte GetRequest = 0xA0;
    /// <summary>GetNextRequest-PDU (Context 1).</summary>
    public const byte GetNextRequest = 0xA1;
    /// <summary>Response-PDU (Context 2).</summary>
    public const byte Response = 0xA2;
    /// <summary>SetRequest-PDU (Context 3).</summary>
    public const byte SetRequest = 0xA3;
    /// <summary>GetBulkRequest-PDU (Context 5).</summary>
    public const byte GetBulkRequest = 0xA5;
    /// <summary>InformRequest-PDU (Context 6).</summary>
    public const byte InformRequest = 0xA6;
    /// <summary>SNMPv2-Trap-PDU (Context 7).</summary>
    public const byte TrapV2 = 0xA7;
    /// <summary>RFC 1157 Trap-PDU (Context 4) — the SNMPv1 trap's own shape; exists only at the wire.</summary>
    public const byte TrapV1 = 0xA4;
    /// <summary>Report-PDU (Context 8).</summary>
    public const byte Report = 0xA8;

    // ---- SNMPv2 exception values (Context, primitive) ----
    /// <summary>noSuchObject (Context 0, primitive).</summary>
    public const byte NoSuchObject = 0x80;
    /// <summary>noSuchInstance (Context 1, primitive).</summary>
    public const byte NoSuchInstance = 0x81;
    /// <summary>endOfMibView (Context 2, primitive).</summary>
    public const byte EndOfMibView = 0x82;
}

/// <summary>Thrown when a datagram cannot be decoded as valid BER (malformed length, truncation, …).</summary>
public sealed class BerException : Exception
{
    /// <summary>Create a decode error.</summary>
    public BerException(string message) : base(message) { }

    // The other two constructors the BCL expects of every exception type (CA1032). Fathom's own SNMP
    // exceptions already carried them; these two did not, which is the kind of asymmetry a caller only
    // discovers when they try to wrap one.
    /// <summary>Initializes the exception.</summary>
    public BerException() { }

    /// <summary>Initializes the exception with a message and the error that caused it.</summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The underlying error.</param>
    public BerException(string message, Exception innerException) : base(message, innerException) { }
}
