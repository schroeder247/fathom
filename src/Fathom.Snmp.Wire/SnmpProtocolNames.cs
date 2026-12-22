// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Diagnostics.CodeAnalysis;

namespace Fathom.Snmp;

/// <summary>
/// <b>A USM protocol by the name an administrator gives it</b> — net-snmp's (<c>SHA</c>, <c>SHA-256</c>, <c>AES</c>,
/// <c>AES-256C</c>) or Fathom's own (<c>HmacSha256</c>, <c>Aes256Reeder</c>), any case — read the same way by every face:
/// the command line's <c>--auth-protocol</c>, the module's <c>-Auth</c>, a configuration file's <c>Auth:</c> and a
/// credential file. They read three ways before: the command line took net-snmp's names and the module and the files took
/// only the enumeration's, so <c>Auth: SHA</c>, written as snmpd.conf writes it, was refused.
/// </summary>
/// <remarks>
/// Static extension members of the enumerations (C# 14), so the parse is spelled on the type it parses:
/// <c>AuthProtocol.ParseName("SHA-256")</c>. Named for what they read, not <c>Parse</c>: <c>AuthProtocol.TryParse</c>
/// would bind to <see cref="Enum.TryParse{TEnum}(string?, out TEnum)"/>, which knows no <c>SHA</c> and says so only
/// by returning <see langword="false"/>. A number is no name: <c>Enum.Parse</c> took <c>4</c> as HMAC-SHA-256.
/// <para>
/// One class per enumeration: a static extension member compiles to a static method of its class, and the receiver is no
/// part of that method's signature, so the two <c>ParseName(string)</c> cannot share one.
/// </para>
/// </remarks>
[SuppressMessage("Design", "CA1034:Nested types should not be visible", Justification = "C# 14 extension blocks compile to nested marker types; there is no nested type in the source")]
public static class SnmpAuthProtocolNames
{
    extension(AuthProtocol)
    {
        /// <summary>The authentication protocol <paramref name="name"/> names, or <see langword="false"/> when it names none.</summary>
        /// <param name="name">net-snmp's name (<c>MD5</c>, <c>SHA</c>, <c>SHA-256</c>…) or the enumeration's (<c>HmacSha256</c>).</param>
        /// <param name="protocol">The protocol, when it names one.</param>
        public static bool TryParseName([NotNullWhen(true)] string? name, out AuthProtocol protocol)
        {
            AuthProtocol? named = name?.Trim().ToUpperInvariant() switch
            {
                null or "" => null,
                "NONE" => AuthProtocol.None,
                "MD5" or "HMACMD5" or "HMAC-MD5" => AuthProtocol.HmacMd5,
                "SHA" or "SHA1" or "SHA-1" or "HMACSHA1" => AuthProtocol.HmacSha1,
                "SHA224" or "SHA-224" or "HMACSHA224" => AuthProtocol.HmacSha224,
                "SHA256" or "SHA-256" or "HMACSHA256" => AuthProtocol.HmacSha256,
                "SHA384" or "SHA-384" or "HMACSHA384" => AuthProtocol.HmacSha384,
                "SHA512" or "SHA-512" or "HMACSHA512" => AuthProtocol.HmacSha512,
                _ => null,
            };
            protocol = named ?? default;
            return named is not null;
        }

        /// <summary>The authentication protocol <paramref name="name"/> names.</summary>
        /// <param name="name">net-snmp's name (<c>MD5</c>, <c>SHA</c>, <c>SHA-256</c>…) or the enumeration's (<c>HmacSha256</c>).</param>
        /// <exception cref="FormatException">It names none; the message lists the names that would.</exception>
        public static AuthProtocol ParseName(string name)
            => AuthProtocol.TryParseName(name, out AuthProtocol protocol) ? protocol : throw new FormatException(AuthProtocol.ParseNameMessage(name));

        /// <summary>What a name that is no authentication protocol is told: the names that would be.</summary>
        /// <param name="name">The name given.</param>
        public static string ParseNameMessage(string? name)
            => $"'{name}' is not an authentication protocol; write MD5, SHA, SHA-224, SHA-256, SHA-384 or SHA-512 (or HmacMd5, HmacSha1, HmacSha224, HmacSha256, HmacSha384, HmacSha512), or None";
    }
}

/// <summary>A USM privacy protocol by the name an administrator gives it: the half of <see cref="SnmpAuthProtocolNames"/> for <see cref="PrivProtocol"/>.</summary>
[SuppressMessage("Design", "CA1034:Nested types should not be visible", Justification = "C# 14 extension blocks compile to nested marker types; there is no nested type in the source")]
public static class SnmpPrivProtocolNames
{
    extension(PrivProtocol)
    {
        /// <summary>The privacy protocol <paramref name="name"/> names, or <see langword="false"/> when it names none.</summary>
        /// <param name="name">net-snmp's name (<c>DES</c>, <c>AES</c>, <c>AES-256</c>, <c>AES-256C</c>…) or the enumeration's (<c>Aes256Reeder</c>).</param>
        /// <param name="protocol">The protocol, when it names one.</param>
        public static bool TryParseName([NotNullWhen(true)] string? name, out PrivProtocol protocol)
        {
            PrivProtocol? named = name?.Trim().ToUpperInvariant() switch
            {
                null or "" => null,
                "NONE" => PrivProtocol.None,
                "DES" => PrivProtocol.Des,
                "AES" or "AES128" or "AES-128" => PrivProtocol.Aes128,
                "AES192" or "AES-192" => PrivProtocol.Aes192,
                "AES256" or "AES-256" => PrivProtocol.Aes256,
                // net-snmp's names for the Reeder key extension Cisco-class devices speak (snmpcmd(1): AES-192C, AES-256C).
                "AES192C" or "AES-192C" or "AES192REEDER" => PrivProtocol.Aes192Reeder,
                "AES256C" or "AES-256C" or "AES256REEDER" => PrivProtocol.Aes256Reeder,
                _ => null,
            };
            protocol = named ?? default;
            return named is not null;
        }

        /// <summary>The privacy protocol <paramref name="name"/> names.</summary>
        /// <param name="name">net-snmp's name (<c>DES</c>, <c>AES</c>, <c>AES-256</c>, <c>AES-256C</c>…) or the enumeration's (<c>Aes256Reeder</c>).</param>
        /// <exception cref="FormatException">It names none; the message lists the names that would.</exception>
        public static PrivProtocol ParseName(string name)
            => PrivProtocol.TryParseName(name, out PrivProtocol protocol) ? protocol : throw new FormatException(PrivProtocol.ParseNameMessage(name));

        /// <summary>What a name that is no privacy protocol is told: the names that would be.</summary>
        /// <param name="name">The name given.</param>
        public static string ParseNameMessage(string? name)
            => $"'{name}' is not a privacy protocol; write DES, AES, AES-192, AES-256, AES-192C or AES-256C (or Des, Aes128, Aes192, Aes256, Aes192Reeder, Aes256Reeder), or None";
    }
}

/// <summary>
/// <b>A protocol version by the name every SNMP tool gives it</b>: <c>1</c>, <c>2c</c>, <c>3</c>, as snmpget's <c>-v</c> takes them, or the
/// enumeration's. The enumeration's numbers are the wire's, where version 1 is 0, so <c>1</c> read as a number is v2c.
/// </summary>
[SuppressMessage("Design", "CA1034:Nested types should not be visible", Justification = "C# 14 extension blocks compile to nested marker types; there is no nested type in the source")]
public static class SnmpVersionNames
{
    extension(SnmpVersion)
    {
        /// <summary>The version <paramref name="name"/> names, or <see langword="false"/> when it names none.</summary>
        /// <param name="name"><c>1</c>, <c>2c</c>, <c>3</c>, or the enumeration's (<c>V2c</c>).</param>
        /// <param name="version">The version, when it names one.</param>
        public static bool TryParseName([NotNullWhen(true)] string? name, out SnmpVersion version)
        {
            SnmpVersion? named = name?.Trim().ToUpperInvariant() switch
            {
                "1" or "V1" => SnmpVersion.V1,
                "2C" or "V2C" => SnmpVersion.V2c,
                "3" or "V3" => SnmpVersion.V3,
                _ => null,
            };
            version = named ?? default;
            return named is not null;
        }

        /// <summary>The version <paramref name="name"/> names.</summary>
        /// <param name="name"><c>1</c>, <c>2c</c>, <c>3</c>, or the enumeration's (<c>V2c</c>).</param>
        /// <exception cref="FormatException">It names none; the message lists the names that would.</exception>
        public static SnmpVersion ParseName(string name)
            => SnmpVersion.TryParseName(name, out SnmpVersion version) ? version : throw new FormatException(SnmpVersion.ParseNameMessage(name));

        /// <summary>What a name that is no version is told: the names that would be.</summary>
        /// <param name="name">The name given.</param>
        public static string ParseNameMessage(string? name) => $"'{name}' is not an SNMP version; write 1, 2c or 3 (or V1, V2c, V3)";
    }
}
