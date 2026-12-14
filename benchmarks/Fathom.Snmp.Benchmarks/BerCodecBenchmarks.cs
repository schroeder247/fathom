// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Buffers;
using BenchmarkDotNet.Attributes;
using Fathom.Snmp;

namespace Fathom.Benchmarks;

/// <summary>
/// A v2c Response carrying one row of an interface table per varbind, encoded and parsed: the path every poll
/// answer takes. The target is no allocation per varbind on parse beyond the values themselves.
/// </summary>
[MemoryDiagnoser]
public class BerCodecBenchmarks
{
    private readonly BerSnmpCodec _codec = new();
    private readonly ArrayBufferWriter<byte> _writer = new(64 * 1024);
    private SnmpMessage _message = null!;
    private ReadOnlyMemory<byte> _datagram;

    /// <summary>Varbinds in the PDU.</summary>
    [Params(1, 50)]
    public int Varbinds { get; set; }

    /// <summary>A Response whose bindings mix the types a table row carries.</summary>
    [GlobalSetup]
    public void Setup()
    {
        Varbind[] bindings = [.. Enumerable.Range(1, Varbinds).Select(static i => (i % 3) switch
        {
            0 => new Varbind(Oid.Parse($"1.3.6.1.2.1.2.2.1.10.{i}"), SnmpValue.Counter32((uint)(i * 1000))),
            1 => new Varbind(Oid.Parse($"1.3.6.1.2.1.31.1.1.1.6.{i}"), SnmpValue.Counter64((ulong)i << 40)),
            _ => new Varbind(Oid.Parse($"1.3.6.1.2.1.2.2.1.2.{i}"), SnmpValue.OctetString($"GigabitEthernet0/{i}")),
        })];
        _message = new SnmpMessage
        {
            Version = SnmpVersion.V2c,
            Community = "public",
            Pdu = new Pdu { Type = PduType.Response, RequestId = 4242, Varbinds = bindings },
        };
        _codec.Encode(_message, _writer);
        _datagram = _writer.WrittenMemory.ToArray();
    }

    /// <summary>Encode into a reused buffer.</summary>
    [Benchmark]
    public int Encode()
    {
        _writer.ResetWrittenCount();
        _codec.Encode(_message, _writer);
        return _writer.WrittenCount;
    }

    /// <summary>Parse the whole message.</summary>
    [Benchmark]
    public int Parse() => _codec.Parse(_datagram).Pdu.Count;

    /// <summary>The transport's demux: the request-id alone.</summary>
    [Benchmark]
    public int PeekRequestId() => _codec.TryPeekRequestId(_datagram, out int id) ? id : -1;
}
