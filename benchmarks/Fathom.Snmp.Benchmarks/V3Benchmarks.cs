// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Text;
using BenchmarkDotNet.Attributes;
using Fathom.Snmp;

namespace Fathom.Benchmarks;

/// <summary>
/// The SNMPv3 envelope at authPriv (HMAC-SHA-256, AES-128): encode with the MAC and the cipher, decode with the
/// lookup, check and decrypt. Keys are localized once in setup, as a channel holds them.
/// </summary>
[MemoryDiagnoser]
public class V3Benchmarks
{
    private static readonly byte[] EngineId = Convert.FromHexString("80001f8880e9e5f0aabbccdd01");
    private static readonly byte[] Salt = Convert.FromHexString("00000001cafebabe");
    private UsmCredentials _credentials = null!;
    private V3Message _message = null!;
    private byte[] _datagram = [];

    /// <summary>Varbinds in the scoped PDU.</summary>
    [Params(1, 50)]
    public int Varbinds { get; set; }

    /// <summary>Localized keys and an encoded datagram to decode.</summary>
    [GlobalSetup]
    public void Setup()
    {
        _credentials = new UsmCredentials
        {
            UserName = "bench",
            Auth = AuthProtocol.HmacSha256,
            AuthKey = UsmCrypto.PasswordToKey(AuthProtocol.HmacSha256, Encoding.ASCII.GetBytes("authpass-01"), EngineId),
            Priv = PrivProtocol.Aes128,
            PrivKey = UsmCrypto.DerivePrivKey(AuthProtocol.HmacSha256, PrivProtocol.Aes128, Encoding.ASCII.GetBytes("privpass-01"), EngineId),
        };
        _message = new V3Message
        {
            MessageId = 271828,
            SecurityLevel = SnmpSecurityLevel.AuthPriv,
            Security = new UsmSecurityParameters { EngineId = EngineId, EngineBoots = 7, EngineTime = 123456, UserName = "bench" },
            ScopedPdu = new ScopedPdu
            {
                ContextEngineId = EngineId,
                Pdu = new Pdu
                {
                    Type = PduType.Response,
                    RequestId = 55,
                    Varbinds = [.. Enumerable.Range(1, Varbinds).Select(static i => new Varbind(Oid.Parse($"1.3.6.1.2.1.2.2.1.10.{i}"), SnmpValue.Counter32((uint)i)))],
                },
            },
        };
        _datagram = V3Codec.Encode(_message, _credentials, Salt);
    }

    /// <summary>Encode, MAC and encrypt.</summary>
    [Benchmark]
    public int Encode() => V3Codec.Encode(_message, _credentials, Salt).Length;

    /// <summary>Decode, verify and decrypt.</summary>
    [Benchmark]
    public int Decode() => V3Codec.Decode(_datagram, _ => _credentials, out bool authenticated, out _).ScopedPdu?.Pdu.Count ?? (authenticated ? 0 : -1);
}
