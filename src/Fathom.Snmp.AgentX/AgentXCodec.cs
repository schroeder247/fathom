// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Buffers;
using System.Buffers.Binary;
using System.Text;
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>AgentX's encoding (RFC 2741 §5, §6)</b>: fixed-width integers in the byte order a PDU's own flag names,
/// OIDs as a sub-identifier count and a compressed <c>1.3.6.1.x</c> prefix, octet strings padded to four octets.
/// Not SNMP's BER: AgentX was designed so a subagent need not carry an ASN.1 codec, and so this one stays the
/// package's own.
/// </summary>
/// <remarks>
/// What a peer sent wrong is an <see cref="InvalidDataException"/> — the BCL's word for a stream in an invalid
/// format — carrying what was wrong, which the master turns into <c>parseError</c> (§7.1 step 2) and a log line.
/// </remarks>
internal static class AgentXCodec
{
    /// <summary>
    /// The largest payload accepted. RFC 2741 sets none; a length beyond any PDU a GetBulk could need is a peer out of
    /// step with the framing, and reading it would hold that much memory for one PDU.
    /// </summary>
    public const int MaxPayload = 1 << 20;

    /// <summary>The longest OID an AgentX OID can carry (§5.1: <c>n_subid</c> is 0..128).</summary>
    public const int MaxSubidentifiers = 128;

    /// <summary>
    /// Read the fixed header. <see langword="false"/> with a reason when the stream cannot be trusted past it —
    /// a version other than 1, a length beyond <see cref="MaxPayload"/> — and the connection has to end, since
    /// nothing after it can be framed (§7.1 step 6: an unparsable header is answered with nothing).
    /// </summary>
    public static bool TryReadHeader(ReadOnlySpan<byte> header, out AgentXHeader parsed, out int payloadLength, out string? fatal)
    {
        parsed = default;
        payloadLength = 0;
        if (header[0] != AgentXHeader.Version)
        {
            fatal = $"AgentX version {header[0]}, where RFC 2741 defines version 1";
            return false;
        }

        var flags = (AgentXFlags)header[2];
        bool big = (flags & AgentXFlags.NetworkByteOrder) != 0;
        uint length = Read32(header[16..], big);
        if (length > MaxPayload)
        {
            fatal = $"a payload of {length} octets, beyond the {MaxPayload} this master reads";
            return false;
        }

        parsed = new AgentXHeader((AgentXPduType)header[1], flags, Read32(header[4..], big), Read32(header[8..], big), Read32(header[12..], big));
        payloadLength = (int)length;
        fatal = null;
        return true;
    }

    /// <summary>
    /// The PDU a header and its payload make; an <see cref="AgentXUnparsable"/> when the payload breaks the grammar,
    /// so the caller can answer <c>parseError</c> to the header it did read.
    /// </summary>
    public static AgentXPdu Decode(AgentXHeader header, ReadOnlySpan<byte> payload)
    {
        try
        {
            return Parse(header, payload);
        }
        catch (InvalidDataException malformed)
        {
            return new AgentXUnparsable(header, malformed.Message);
        }
    }

    private static AgentXPdu Parse(AgentXHeader header, ReadOnlySpan<byte> payload)
    {
        var read = new AgentXReader(payload, header.NetworkByteOrder);
        string? context = Contextual(header.Type) && (header.Flags & AgentXFlags.NonDefaultContext) != 0
            ? Encoding.UTF8.GetString(read.Octets("the context"))
            : null;

        AgentXPdu pdu = header.Type switch
        {
            AgentXPduType.Open => Open(header, ref read),
            AgentXPduType.Close => Close(header, ref read),
            AgentXPduType.Register => Register(header, ref read, withTimeout: true),
            AgentXPduType.Unregister => Register(header, ref read, withTimeout: false),
            AgentXPduType.Get or AgentXPduType.GetNext => new AgentXGet(header, Ranges(ref read)),
            AgentXPduType.GetBulk => GetBulk(header, ref read),
            AgentXPduType.TestSet or AgentXPduType.Notify or AgentXPduType.IndexAllocate or AgentXPduType.IndexDeallocate
                => new AgentXVarbinds(header, Varbinds(ref read)),
            AgentXPduType.CommitSet or AgentXPduType.UndoSet or AgentXPduType.CleanupSet or AgentXPduType.Ping
                => new AgentXBare(header),
            AgentXPduType.AddAgentCaps => new AgentXAgentCaps(header, read.Oid(out _, "the capabilities' id"), Encoding.UTF8.GetString(Description(read.Octets("the capabilities' description"), "the capabilities' description"))),
            AgentXPduType.RemoveAgentCaps => new AgentXAgentCaps(header, read.Oid(out _, "the capabilities' id"), null),
            AgentXPduType.Response => Response(header, ref read),
            _ => throw new InvalidDataException($"PDU type {(byte)header.Type}, which RFC 2741 §6.1 does not define"),
        };
        if (!read.End || payload.Length % 4 != 0) throw new InvalidDataException("unexpected or unaligned AgentX payload");
        return pdu with { Context = context };
    }

    /// <summary>Whether a PDU of this type may carry a context (§6.1.1).</summary>
    public static bool Contextual(AgentXPduType type) => type is AgentXPduType.Register or AgentXPduType.Unregister
        or AgentXPduType.Get or AgentXPduType.GetNext or AgentXPduType.GetBulk or AgentXPduType.TestSet
        or AgentXPduType.Notify or AgentXPduType.Ping or AgentXPduType.IndexAllocate or AgentXPduType.IndexDeallocate
        or AgentXPduType.AddAgentCaps or AgentXPduType.RemoveAgentCaps;

    // RFC 2741 §6.2.1 and §6.2.15: a description is a DisplayString of at most 255 octets. The master keeps it for the
    // session's life, serves it in its own MIB and writes it to the log, so one a megabyte long is refused, not kept.
    private static byte[] Description(byte[] octets, string what)
        => octets.Length <= MaxDescription
            ? octets
            : throw new InvalidDataException($"{what} is {octets.Length} octets, where RFC 2741 allows a description {MaxDescription}");

    /// <summary>The most octets a session's or a capability's description may be (RFC 2741 §6.2.1: a DisplayString).</summary>
    public const int MaxDescription = 255;

    private static AgentXOpen Open(AgentXHeader header, ref AgentXReader read)
    {
        byte timeout = read.Byte("o.timeout");
        read.Skip(3, "the Open's reserved octets");
        Oid id = read.Oid(out _, "o.id");
        return new AgentXOpen(header, timeout, id, Encoding.UTF8.GetString(Description(read.Octets("o.descr"), "o.descr")));
    }

    private static AgentXClose Close(AgentXHeader header, ref AgentXReader read)
    {
        var reason = (AgentXCloseReason)read.Byte("c.reason");
        if ((byte)reason is < 1 or > 6) throw new InvalidDataException("unknown close reason");
        read.Skip(3, "the Close's reserved octets");
        return new AgentXClose(header, reason);
    }

    private static AgentXRegister Register(AgentXHeader header, ref AgentXReader read, bool withTimeout)
    {
        byte timeout = read.Byte(withTimeout ? "r.timeout" : "the Unregister's reserved octet");
        byte priority = read.Byte("the priority");
        byte rangeSubid = read.Byte("the range_subid");
        read.Skip(1, "the registration's reserved octet");
        Oid subtree = read.Oid(out _, "the subtree");
        uint upperBound = rangeSubid == 0 ? 0 : read.UInt32("the upper_bound");
        return new AgentXRegister(header, withTimeout ? timeout : (byte)0, priority, rangeSubid, subtree, upperBound);
    }

    private static AgentXGetBulk GetBulk(AgentXHeader header, ref AgentXReader read)
    {
        ushort nonRepeaters = read.UInt16("g.non_repeaters");
        ushort maxRepetitions = read.UInt16("g.max_repetitions");
        return new AgentXGetBulk(header, nonRepeaters, maxRepetitions, Ranges(ref read));
    }

    private static AgentXResponse Response(AgentXHeader header, ref AgentXReader read)
    {
        uint sysUpTime = read.UInt32("res.sysUpTime");
        ushort error = read.UInt16("res.error");
        ushort index = read.UInt16("res.index");
        return new AgentXResponse(header, sysUpTime, error, index, Varbinds(ref read));
    }

    private static List<AgentXSearchRange> Ranges(ref AgentXReader read)
    {
        var ranges = new List<AgentXSearchRange>();
        while (!read.End)
        {
            Oid start = read.Oid(out bool include, "a SearchRange's start");
            Oid end = read.Oid(out bool includeEnd, "a SearchRange's end");
            if (includeEnd) throw new InvalidDataException("a SearchRange end is exclusive");
            ranges.Add(new AgentXSearchRange(start, include, end));
        }
        return ranges;
    }

    private static List<Varbind> Varbinds(ref AgentXReader read)
    {
        var varbinds = new List<Varbind>();
        while (!read.End) varbinds.Add(read.Varbind());
        return varbinds;
    }

    /// <summary>The PDU on the wire, header and payload, in the byte order its header's flag names.</summary>
    public static byte[] Encode(AgentXPdu pdu)
    {
        ArgumentNullException.ThrowIfNull(pdu);
        AgentXHeader header = pdu.Header;
        AgentXFlags flags = header.Flags & ~AgentXFlags.NonDefaultContext;
        bool contextual = pdu.Context is not null && Contextual(header.Type);
        if (contextual) flags |= AgentXFlags.NonDefaultContext;

        var write = new AgentXWriter(header.NetworkByteOrder);
        write.Zeros(AgentXHeader.Size);
        if (contextual) write.Octets(Encoding.UTF8.GetBytes(pdu.Context!));

        switch (pdu)
        {
            case AgentXOpen open:
                write.Byte(open.Timeout);
                write.Zeros(3);
                write.Oid(open.Id);
                write.Octets(Encoding.UTF8.GetBytes(open.Description));
                break;
            case AgentXClose close:
                write.Byte((byte)close.Reason);
                write.Zeros(3);
                break;
            case AgentXRegister register:
                write.Byte(header.Type == AgentXPduType.Register ? register.Timeout : (byte)0);
                write.Byte(register.Priority);
                write.Byte(register.RangeSubid);
                write.Zeros(1);
                write.Oid(register.Subtree);
                if (register.RangeSubid != 0) write.UInt32(register.UpperBound);
                break;
            case AgentXGet get:
                foreach (AgentXSearchRange range in get.Ranges) write.Range(range);
                break;
            case AgentXGetBulk bulk:
                write.UInt16(bulk.NonRepeaters);
                write.UInt16(bulk.MaxRepetitions);
                foreach (AgentXSearchRange range in bulk.Ranges) write.Range(range);
                break;
            case AgentXVarbinds list:
                foreach (Varbind varbind in list.Varbinds) write.Varbind(varbind);
                break;
            case AgentXAgentCaps caps:
                write.Oid(caps.Id);
                if (header.Type == AgentXPduType.AddAgentCaps) write.Octets(Encoding.UTF8.GetBytes(caps.Description ?? string.Empty));
                break;
            case AgentXResponse response:
                write.UInt32(response.SysUpTime);
                write.UInt16(response.Error);
                write.UInt16(response.Index);
                foreach (Varbind varbind in response.Varbinds) write.Varbind(varbind);
                break;
            case AgentXBare:
                break;
            default:
                throw new ArgumentException($"{pdu.GetType().Name} is not a PDU this codec writes", nameof(pdu));
        }

        byte[] encoded = write.ToArray();
        Span<byte> head = encoded.AsSpan(0, AgentXHeader.Size);
        head[0] = AgentXHeader.Version;
        head[1] = (byte)header.Type;
        head[2] = (byte)flags;
        head[3] = 0;
        Write32(head[4..], header.SessionId, header.NetworkByteOrder);
        Write32(head[8..], header.TransactionId, header.NetworkByteOrder);
        Write32(head[12..], header.PacketId, header.NetworkByteOrder);
        Write32(head[16..], (uint)(encoded.Length - AgentXHeader.Size), header.NetworkByteOrder);
        return encoded;
    }

    /// <summary>The AgentX value type of an SMI type (§5.4): the BER tag number, which is how the RFC chose them.</summary>
    public static ushort TypeOf(SmiType type) => type switch
    {
        SmiType.Integer => 2,
        SmiType.OctetString => 4,
        SmiType.Null => 5,
        SmiType.ObjectIdentifier => 6,
        SmiType.IpAddress => 64,
        SmiType.Counter32 => 65,
        SmiType.Gauge32 => 66,
        SmiType.TimeTicks => 67,
        SmiType.Opaque => 68,
        SmiType.Counter64 => 70,
        SmiType.NoSuchObject => 128,
        SmiType.NoSuchInstance => 129,
        SmiType.EndOfMibView => 130,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "a value AgentX cannot carry"),
    };

    internal static uint Read32(ReadOnlySpan<byte> bytes, bool big)
        => big ? BinaryPrimitives.ReadUInt32BigEndian(bytes) : BinaryPrimitives.ReadUInt32LittleEndian(bytes);

    private static void Write32(Span<byte> bytes, uint value, bool big)
    {
        if (big) BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        else BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
    }

    /// <summary>The zero octets that bring an octet string of <paramref name="length"/> to a four-octet boundary (§5.3).</summary>
    public static int Padding(int length) => (4 - (length & 3)) & 3;
}

/// <summary>A cursor over one payload, in its PDU's byte order; every read names what it was reading, for the error.</summary>
internal ref struct AgentXReader(ReadOnlySpan<byte> payload, bool bigEndian)
{
    private ReadOnlySpan<byte> _rest = payload;

    public readonly bool End => _rest.IsEmpty;

    private ReadOnlySpan<byte> Take(int count, string what)
    {
        if (count < 0 || _rest.Length < count) throw new InvalidDataException($"the payload ends inside {what}");
        ReadOnlySpan<byte> taken = _rest[..count];
        _rest = _rest[count..];
        return taken;
    }

    public void Skip(int count, string what) => Take(count, what);

    public byte Byte(string what) => Take(1, what)[0];

    public ushort UInt16(string what) => bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(Take(2, what)) : BinaryPrimitives.ReadUInt16LittleEndian(Take(2, what));

    public uint UInt32(string what) => AgentXCodec.Read32(Take(4, what), bigEndian);

    public ulong UInt64(string what) => bigEndian ? BinaryPrimitives.ReadUInt64BigEndian(Take(8, what)) : BinaryPrimitives.ReadUInt64LittleEndian(Take(8, what));

    /// <summary>An OID (§5.1); a non-zero prefix stands for <c>1.3.6.1.prefix</c>, and the include flag comes back beside it.</summary>
    public Oid Oid(out bool include, string what)
    {
        byte count = Byte(what);
        byte prefix = Byte(what);
        include = Byte(what) switch { 0 => false, 1 => true, _ => throw new InvalidDataException("invalid include flag") };
        Skip(1, what);
        if (count + (prefix == 0 ? 0 : 5) > AgentXCodec.MaxSubidentifiers)
            throw new InvalidDataException($"{what} has {count} sub-identifiers, where RFC 2741 §5.1 allows {AgentXCodec.MaxSubidentifiers}");

        int head = prefix == 0 ? 0 : 5;
        uint[] arcs = new uint[head + count];
        if (prefix != 0) (arcs[0], arcs[1], arcs[2], arcs[3], arcs[4]) = (1u, 3u, 6u, 1u, prefix);
        for (int i = head; i < arcs.Length; i++) arcs[i] = UInt32(what);
        return new Oid(arcs);
    }

    /// <summary>An octet string (§5.3): its length, its octets, and the padding to four.</summary>
    public byte[] Octets(string what)
    {
        uint length = UInt32(what);
        if (length > _rest.Length) throw new InvalidDataException($"{what} claims {length} octets where {_rest.Length} remain");
        byte[] octets = Take((int)length, what).ToArray();
        Skip(AgentXCodec.Padding((int)length), what);
        return octets;
    }

    /// <summary>A VarBind (§5.4).</summary>
    public Varbind Varbind()
    {
        ushort type = UInt16("a VarBind's type");
        Skip(2, "a VarBind's reserved octets");
        Oid name = Oid(out _, "a VarBind's name");
        SnmpValue value = type switch
        {
            2 => SnmpValue.Integer(unchecked((int)UInt32("an Integer"))),
            4 => SnmpValue.OctetString(Octets("an OCTET STRING")),
            5 => SnmpValue.Null,
            6 => SnmpValue.ObjectIdentifier(Oid(out _, "an OBJECT IDENTIFIER value")),
            64 => Address(Octets("an IpAddress")),
            65 => SnmpValue.Counter32(UInt32("a Counter32")),
            66 => SnmpValue.Gauge32(UInt32("a Gauge32")),
            67 => SnmpValue.TimeTicks(UInt32("a TimeTicks")),
            68 => SnmpValue.Opaque(Octets("an Opaque")),
            70 => SnmpValue.Counter64(UInt64("a Counter64")),
            128 => SnmpValue.Exception(SmiType.NoSuchObject),
            129 => SnmpValue.Exception(SmiType.NoSuchInstance),
            130 => SnmpValue.Exception(SmiType.EndOfMibView),
            _ => throw new InvalidDataException($"value type {type} at {name}, which RFC 2741 §5.4 does not define"),
        };
        return new Varbind(name, value);

        static SnmpValue Address(byte[] octets) => octets.Length == 4
            ? SnmpValue.IpAddress(octets)
            : throw new InvalidDataException($"an IpAddress of {octets.Length} octets, where it has four");
    }
}

/// <summary>A PDU being written, in one byte order: <see cref="ArrayBufferWriter{T}"/> underneath, so it grows as the BCL grows it.</summary>
internal sealed class AgentXWriter(bool bigEndian)
{
    private readonly ArrayBufferWriter<byte> _buffer = new(128);

    public void Byte(byte value)
    {
        _buffer.GetSpan(1)[0] = value;
        _buffer.Advance(1);
    }

    public void Zeros(int count)
    {
        _buffer.GetSpan(count)[..count].Clear();
        _buffer.Advance(count);
    }

    public void UInt16(ushort value)
    {
        Span<byte> span = _buffer.GetSpan(2);
        if (bigEndian) BinaryPrimitives.WriteUInt16BigEndian(span, value);
        else BinaryPrimitives.WriteUInt16LittleEndian(span, value);
        _buffer.Advance(2);
    }

    public void UInt32(uint value)
    {
        Span<byte> span = _buffer.GetSpan(4);
        if (bigEndian) BinaryPrimitives.WriteUInt32BigEndian(span, value);
        else BinaryPrimitives.WriteUInt32LittleEndian(span, value);
        _buffer.Advance(4);
    }

    public void UInt64(ulong value)
    {
        Span<byte> span = _buffer.GetSpan(8);
        if (bigEndian) BinaryPrimitives.WriteUInt64BigEndian(span, value);
        else BinaryPrimitives.WriteUInt64LittleEndian(span, value);
        _buffer.Advance(8);
    }

    /// <summary>
    /// An OID (§5.1), its <c>1.3.6.1.x</c> head compressed into the prefix octet whenever it has one — the encoding
    /// the RFC introduced the prefix for, and the one net-snmp writes.
    /// </summary>
    public void Oid(Oid oid, bool include = false)
    {
        ReadOnlySpan<uint> arcs = oid.Arcs;
        bool compressed = arcs.Length >= 5 && arcs[..4].SequenceEqual([1u, 3u, 6u, 1u]) && arcs[4] is > 0 and <= byte.MaxValue;
        ReadOnlySpan<uint> encoded = compressed ? arcs[5..] : arcs;
        if (arcs.Length > AgentXCodec.MaxSubidentifiers)
            throw new ArgumentException($"{oid} is longer than the {AgentXCodec.MaxSubidentifiers} sub-identifiers an AgentX OID carries (RFC 2741 §5.1)", nameof(oid));

        Byte((byte)encoded.Length);
        Byte(compressed ? (byte)arcs[4] : (byte)0);
        Byte(include ? (byte)1 : (byte)0);
        Byte(0);
        foreach (uint arc in encoded) UInt32(arc);
    }

    public void Octets(ReadOnlySpan<byte> octets)
    {
        UInt32((uint)octets.Length);
        octets.CopyTo(_buffer.GetSpan(octets.Length));
        _buffer.Advance(octets.Length);
        Zeros(AgentXCodec.Padding(octets.Length));
    }

    public void Range(AgentXSearchRange range)
    {
        Oid(range.Start, range.Include);
        Oid(range.End);
    }

    public void Varbind(Varbind varbind)
    {
        SnmpValue value = varbind.Value;
        UInt16(AgentXCodec.TypeOf(value.Type));
        Zeros(2);
        Oid(varbind.Oid);
        switch (value.Type)
        {
            case SmiType.Integer:
                UInt32(unchecked((uint)(int)value.AsInt64()));
                break;
            case SmiType.Counter32 or SmiType.Gauge32 or SmiType.TimeTicks:
                UInt32(unchecked((uint)value.AsInt64()));
                break;
            case SmiType.Counter64:
                UInt64(value.AsUInt64());
                break;
            case SmiType.OctetString or SmiType.Opaque or SmiType.IpAddress:
                Octets(value.AsBytes());
                break;
            case SmiType.ObjectIdentifier:
                Oid(value.AsOid());
                break;
            default:
                break;                                                                   // NULL and the three exceptions carry no data
        }
    }

    public byte[] ToArray() => _buffer.WrittenSpan.ToArray();
}
