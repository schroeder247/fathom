// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Buffers;
using Fathom.Asn;

namespace Fathom.Snmp;

/// <summary>
/// The DI seam for SNMP wire (de)serialization — behind an interface so it is swappable and testable,
/// implemented over the static zero-copy <see cref="VarbindCodec"/> so the hot path stays allocation-light.
/// </summary>
public interface ISnmpCodec
{
    /// <summary>Encode a full SNMP message tail-first into <paramref name="writer"/>.</summary>
    void Encode(SnmpMessage message, IBufferWriter<byte> writer);

    /// <summary>Parse a full SNMP message from a datagram (slices <paramref name="datagram"/> in place).</summary>
    SnmpMessage Parse(ReadOnlyMemory<byte> datagram);

    /// <summary>
    /// Extract just the PDU request-id without materializing the message — the transport's demux key.
    /// Returns false for a datagram that is not a well-formed v1/v2c message.
    /// </summary>
    bool TryPeekRequestId(ReadOnlyMemory<byte> datagram, out int requestId);

    /// <summary>
    /// The version a datagram declares, without decoding the rest of it.
    /// </summary>
    /// <remarks>
    /// A listener has to know which envelope arrived before it can know who may open it: a v3 body is
    /// authenticated and possibly encrypted, so anything past the header is not the listener's to look at.
    /// Reading only the version is the whole of what it may do.
    /// </remarks>
    /// <param name="datagram">The received bytes.</param>
    /// <param name="version">What it declared.</param>
    bool TryPeekVersion(ReadOnlyMemory<byte> datagram, out SnmpVersion version);
}

/// <summary>The PDU tag — which SNMP operation a PDU carries. Values are the wire identifier octets.</summary>
public enum PduType : byte
{
    /// <summary>GetRequest.</summary>
    GetRequest = AsnIdentifiers.GetRequest,
    /// <summary>GetNextRequest.</summary>
    GetNextRequest = AsnIdentifiers.GetNextRequest,
    /// <summary>Response.</summary>
    Response = AsnIdentifiers.Response,
    /// <summary>SetRequest.</summary>
    SetRequest = AsnIdentifiers.SetRequest,
    /// <summary>GetBulkRequest (error-status/index slots carry non-repeaters/max-repetitions).</summary>
    GetBulkRequest = AsnIdentifiers.GetBulkRequest,
    /// <summary>InformRequest.</summary>
    InformRequest = AsnIdentifiers.InformRequest,
    /// <summary>SNMPv2-Trap.</summary>
    TrapV2 = AsnIdentifiers.TrapV2,
    /// <summary>Report.</summary>
    Report = AsnIdentifiers.Report,
}

/// <summary>
/// A Protocol Data Unit: an operation, a request-id for response correlation, the error slots, and the
/// varbind list. For GetBulk the <see cref="ErrorStatus"/>/<see cref="ErrorIndex"/> slots carry
/// non-repeaters/max-repetitions (exposed via <see cref="NonRepeaters"/>/<see cref="MaxRepetitions"/>).
/// </summary>
public sealed record Pdu : IReadOnlyList<Varbind>
{
    /// <summary>The operation.</summary>
    public required PduType Type { get; init; }
    /// <summary>Request identifier used to correlate a response to its request.</summary>
    public int RequestId { get; init; }
    /// <summary>Error status (0 = noError); doubles as non-repeaters in a GetBulk.</summary>
    public int ErrorStatus { get; init; }
    /// <summary>Error index; doubles as max-repetitions in a GetBulk.</summary>
    public int ErrorIndex { get; init; }
    /// <summary>The variable bindings.</summary>
    public IReadOnlyList<Varbind> Varbinds { get; init; } = Array.Empty<Varbind>();

    /// <summary>GetBulk non-repeaters (aliases <see cref="ErrorStatus"/>).</summary>
    public int NonRepeaters { get => ErrorStatus; init => ErrorStatus = value; }

    /// <summary>
    /// The error-status by name — the same field as <see cref="ErrorStatus"/>, read and written as
    /// <see cref="SnmpErrorStatus"/>, which is how an agent says <c>NotWritable</c> rather than <c>17</c>.
    /// </summary>
    public SnmpErrorStatus Status { get => (SnmpErrorStatus)ErrorStatus; init => ErrorStatus = (int)value; }
    /// <summary>GetBulk max-repetitions (aliases <see cref="ErrorIndex"/>).</summary>
    public int MaxRepetitions { get => ErrorIndex; init => ErrorIndex = value; }

    /// <summary>
    /// Value equality over the varbinds too. A <c>record</c> promises value semantics, but the compiler's
    /// generated comparison uses <see cref="EqualityComparer{T}.Default"/> per property — which, for an
    /// <see cref="IReadOnlyList{T}"/>, is REFERENCE equality. Two PDUs carrying identical bindings would
    /// otherwise compare unequal, quietly breaking <c>Distinct</c>, dictionary keys, and every assertion
    /// that trusts the record contract.
    /// </summary>
    /// <param name="other">The PDU to compare with.</param>
    public bool Equals(Pdu? other)
        => other is not null
           && Type == other.Type
           && RequestId == other.RequestId
           && ErrorStatus == other.ErrorStatus
           && ErrorIndex == other.ErrorIndex
           && Varbinds.SequenceEqual(other.Varbinds);

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Type);
        hash.Add(RequestId);
        hash.Add(ErrorStatus);
        hash.Add(ErrorIndex);
        foreach (Varbind varbind in Varbinds) hash.Add(varbind);
        return hash.ToHashCode();
    }

    // ---- IReadOnlyList<Varbind>: a PDU reads as its variable bindings (foreach / indexer / LINQ) ----
    /// <summary>The varbind at <paramref name="index"/>.</summary>
    public Varbind this[int index] => Varbinds[index];
    /// <summary>Number of varbinds.</summary>
    public int Count => Varbinds.Count;
    /// <summary>Enumerate the varbinds.</summary>
    public IEnumerator<Varbind> GetEnumerator() => Varbinds.GetEnumerator();
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => Varbinds.GetEnumerator();
}

/// <summary>An SNMP v1/v2c message: version, the community, and a PDU (the v3 shape is <c>V3Message</c>).</summary>
public sealed record SnmpMessage
{
    /// <summary>Protocol version.</summary>
    public required SnmpVersion Version { get; init; }
    /// <summary>The v1/v2c community string.</summary>
    public string Community { get; init; } = "public";
    /// <summary>The PDU.</summary>
    public required Pdu Pdu { get; init; }

    // The community is a shared secret, and the synthesized record ToString would print it into any log or
    // exception that renders the message. PrintMembers is the record's own seam for shaping that output, so
    // the rest of the synthesized formatting (type name, braces, equality) stays exactly as the language makes it.
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("Version = ").Append(Version).Append(", Community = ***, Pdu = ").Append(Pdu);
        return true;
    }
}

/// <summary>
/// Maps the typed <see cref="Varbind"/> model to/from BER varbinds — <c>SEQUENCE { OID, value }</c> —
/// using the zero-copy <see cref="BerReader"/>/<see cref="BerWriter"/>. Static and allocation-light:
/// encoding writes into a caller buffer; decoding slices the datagram (only OID arcs and octet payloads
/// materialize).
/// </summary>
internal static class VarbindCodec
{
    /// <summary>Encode one varbind (tail-first): value, then OID, then the SEQUENCE header.</summary>
    public static void Encode(ref BerWriter writer, in Varbind variable)
    {
        int mark = writer.Length;
        EncodeValue(ref writer, variable.Value);          // last child → written first
        writer.WriteOid(variable.Oid.Arcs);               // first child → written second
        writer.WriteHeader(AsnIdentifiers.Sequence, writer.Length - mark);
    }

    private static void EncodeValue(ref BerWriter w, in SnmpValue value)
    {
        switch (value.Type)
        {
            // The decoder's bound (RFC 3416 §3: an INTEGER value is -2147483648..2147483647), so the encoder
            // writes nothing the decoder refuses -- five octets a conformant peer drops, sent under Fathom's name.
            case SmiType.Integer when value.AsInt64() is < int.MinValue or > int.MaxValue:
                throw new BerException($"INTEGER {value.AsInt64()} is outside Integer32 (RFC 3416 §3) and has no encoding");
            case SmiType.IpAddress when value.AsBytes().Length != 4:
                throw new BerException("IpAddress requires four octets");
            case SmiType.OctetString when value.AsBytes().Length > ushort.MaxValue:
                throw new BerException("OCTET STRING exceeds 65535 octets");
            case SmiType.Counter32 or SmiType.Gauge32 or SmiType.TimeTicks when value.AsUInt64() > uint.MaxValue:
                throw new BerException("unsigned value exceeds 32 bits");
            case SmiType.Integer: w.WriteSignedInteger(value.AsInt64()); break;
            case SmiType.OctetString: w.WriteOctetString(value.AsBytes()); break;
            case SmiType.Null: w.WriteNull(); break;
            case SmiType.ObjectIdentifier: w.WriteOid(value.AsOid().Arcs); break;
            case SmiType.IpAddress: w.WriteOctetString(value.AsBytes(), AsnIdentifiers.IpAddress); break;
            case SmiType.Counter32: w.WriteUnsignedInteger(value.AsUInt64(), AsnIdentifiers.Counter32); break;
            case SmiType.Gauge32: w.WriteUnsignedInteger(value.AsUInt64(), AsnIdentifiers.Gauge32); break;
            case SmiType.TimeTicks: w.WriteUnsignedInteger(value.AsUInt64(), AsnIdentifiers.TimeTicks); break;
            case SmiType.Opaque: w.WriteOctetString(value.AsBytes(), AsnIdentifiers.Opaque); break;
            case SmiType.Counter64: w.WriteUnsignedInteger(value.AsUInt64(), AsnIdentifiers.Counter64); break;
            case SmiType.NoSuchObject: w.WriteNull(AsnIdentifiers.NoSuchObject); break;
            case SmiType.NoSuchInstance: w.WriteNull(AsnIdentifiers.NoSuchInstance); break;
            case SmiType.EndOfMibView: w.WriteNull(AsnIdentifiers.EndOfMibView); break;
            default: throw new BerException($"unencodable SMI type {value.Type}");
        }
    }

    /// <summary>Decode one varbind from a self-contained BER SEQUENCE.</summary>
    public static Varbind Decode(ReadOnlySpan<byte> sequenceTlv)
    {
        var outer = new BerReader(sequenceTlv);
        Varbind value = Decode(ref outer);
        PduCodec.RequireEnd(outer);
        return value;
    }

    /// <summary>Decode one varbind, advancing <paramref name="reader"/> past it.</summary>
    public static Varbind Decode(ref BerReader reader)
    {
        BerReader seq = reader.ReadConstructed(AsnIdentifiers.Sequence);

        AsnTag oidTag = seq.ReadTlv(out ReadOnlySpan<byte> oidContent);
        if (oidTag.Value != AsnIdentifiers.ObjectIdentifier) throw new BerException("varbind: expected an OID name");
        Span<uint> arcs = stackalloc uint[BerReader.MaxOidArcs];
        int n = BerReader.DecodeOid(oidContent, arcs);
        var oid = Oid.Wrap(arcs[..n].ToArray());

        AsnTag valTag = seq.ReadTlv(out ReadOnlySpan<byte> valContent);
        PduCodec.RequireEnd(seq);
        return new Varbind(oid, DecodeValue(valTag, valContent));
    }

    // The decode is where a peer's bytes meet the SMI's bounds (RFC 2578 §7.1): BER carries an INTEGER of any
    // width and an OCTET STRING of any length, a syntax does not. Each value is read THROUGH its bound, so
    // nothing above the codec -- a rendering, a typed read, a recording -- ever holds one outside it.
    private static SnmpValue DecodeValue(AsnTag tag, ReadOnlySpan<byte> content) => tag.Value switch
    {
        AsnIdentifiers.Integer => SnmpValue.Integer(DecodeInt32(content)),
        AsnIdentifiers.OctetString when content.Length > ushort.MaxValue => throw new BerException("OCTET STRING exceeds 65535 octets"),
        AsnIdentifiers.OctetString => SnmpValue.Owned(SmiType.OctetString, content.ToArray()),
        AsnIdentifiers.Null => Empty(content, tag, SnmpValue.Null),
        AsnIdentifiers.ObjectIdentifier => SnmpValue.ObjectIdentifier(DecodeOid(content)),
        AsnIdentifiers.IpAddress => SnmpValue.Owned(SmiType.IpAddress, DecodeIpAddress(content)),
        AsnIdentifiers.Counter32 => SnmpValue.Counter32(DecodeUInt32(content)),
        AsnIdentifiers.Gauge32 => SnmpValue.Gauge32(DecodeUInt32(content)),
        AsnIdentifiers.TimeTicks => SnmpValue.TimeTicks(DecodeUInt32(content)),
        AsnIdentifiers.Opaque => SnmpValue.Owned(SmiType.Opaque, content.ToArray()),
        AsnIdentifiers.Counter64 => SnmpValue.Counter64(BerReader.DecodeUnsignedInteger(content)),
        AsnIdentifiers.NoSuchObject => Empty(content, tag, SnmpValue.Exception(SmiType.NoSuchObject)),
        AsnIdentifiers.NoSuchInstance => Empty(content, tag, SnmpValue.Exception(SmiType.NoSuchInstance)),
        AsnIdentifiers.EndOfMibView => Empty(content, tag, SnmpValue.Exception(SmiType.EndOfMibView)),
        _ => throw new BerException($"undecodable value tag {tag}"),
    };

    // X.690 §8.8.2: a NULL has no contents octets, and RFC 3416 §3 makes the three exception values IMPLICIT NULLs.
    private static SnmpValue Empty(ReadOnlySpan<byte> content, AsnTag tag, SnmpValue value)
        => content.IsEmpty ? value : throw new BerException($"{tag} carries {content.Length} octet(s); a NULL has none (X.690 §8.8.2)");

    // RFC 3416 §3 bounds an INTEGER value to Integer32 (RFC 2578 §7.1.1). A wider one is refused rather than
    // read into 64 bits and narrowed by whoever asks for an int, which reports a number the agent never held.
    private static int DecodeInt32(ReadOnlySpan<byte> content)
    {
        long value = BerReader.DecodeSignedInteger(content);
        if (value is < int.MinValue or > int.MaxValue) throw new BerException("INTEGER exceeds Integer32 (RFC 3416 §3)");
        return (int)value;
    }

    // RFC 2578 §7.1.5: an IpAddress is exactly four octets.
    private static byte[] DecodeIpAddress(ReadOnlySpan<byte> content)
        => content.Length == 4
            ? content.ToArray()
            : throw new BerException($"IpAddress is {content.Length} octet(s); RFC 2578 §7.1.5 fixes it at four");

    private static Oid DecodeOid(ReadOnlySpan<byte> content)
    {
        Span<uint> arcs = stackalloc uint[BerReader.MaxOidArcs];
        int n = BerReader.DecodeOid(content, arcs);
        return Oid.Wrap(arcs[..n].ToArray());
    }

    // Reject a 32-bit SNMP integer whose value exceeds UInt32 rather than silently truncating it.
    private static uint DecodeUInt32(ReadOnlySpan<byte> content)
    {
        ulong value = BerReader.DecodeUnsignedInteger(content);
        if (value > uint.MaxValue) throw new BerException("32-bit SNMP integer exceeds UInt32");
        return (uint)value;
    }
}

/// <summary>
/// The <see cref="ISnmpCodec"/> — a zero-copy BER v1/v2c message codec over Fathom.Snmp.Asn, and the one
/// <c>AddFathom</c> registers (a container may register its own before it). Stateless and thread-safe, so it is
/// registered as a singleton. Encoding rents one scratch buffer and writes the whole message tail-first;
/// parsing slices the datagram (only OID arcs, octet payloads, and the community string materialize).
/// v3/USM message wrapping is not layered here: it lives in <c>V3Codec</c>, which shares
/// <c>PduCodec</c> so both encode a PDU byte-identically.
/// </summary>
public sealed class BerSnmpCodec : ISnmpCodec
{
    private const int MaxDatagram = 65507; // max UDP payload over IPv4

    /// <inheritdoc/>
    public void Encode(SnmpMessage message, IBufferWriter<byte> writer)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(writer);
        byte[] rent = ArrayPool<byte>.Shared.Rent(MaxDatagram);
        var w = new BerWriter(rent);
        try
        {
            WriteMessage(ref w, message);
            writer.Write(w.Encoded);
        }
        finally
        {
            // The message carries the community in the clear; the pool is the process's, so what was written is
            // zeroed before another renter can read it. Only the tail was written (BerWriter is tail-first).
            PooledScratch.Return(rent, w.Length);
        }
    }

    private static void WriteMessage(ref BerWriter w, SnmpMessage m)
    {
        int mark = w.Length;
        // RFC 3584 §4.3, applied where every response passes and nowhere else: an agent decides in RFC
        // 3416's vocabulary — notWritable, wrongType, commitFailed — and a v1 manager's enumeration stops
        // at genErr(5), so the translation belongs to the wire rather than to each agent that might forget
        // it. Identity for v2c; v3 does not come through here at all.
        // A v2 notification leaving at version 1 goes out as the RFC 1157 Trap-PDU (RFC 3584 §3.2) —
        // the model never carries the v1 shape, the wire does, like the error-status dialect.
        if (m.Version == SnmpVersion.V1 && m.Pdu.Type == PduType.TrapV2)
            PduCodec.WriteTrapV1(ref w, TrapV1Translation.ToV1(m.Pdu));
        else
            PduCodec.WritePdu(ref w, SnmpErrorStatus.ForVersion(m.Version, m.Pdu));   // last field → written first
        // The community is a security name (RFC 3584 §2.1 → RFC 3411 SnmpAdminString), so SnmpText decides
        // how it encodes — one place, because identities and values want different answers and every site
        // that restates the rule is a site that can restate it wrong.
        //
        // Sized in BYTES, not chars: one char can cost three UTF-8 bytes, so a char-sized span is both the
        // wrong threshold and, past it, too small for what is written into it.
        int byteCount = SnmpText.AdminString.GetByteCount(m.Community);
        // Constant-size stackalloc with a pooled fallback: the community is caller-controlled, and an
        // unbounded stackalloc sized by it would be an uncatchable stack overflow.
        byte[]? rented = byteCount > 256 ? ArrayPool<byte>.Shared.Rent(byteCount) : null;
        Span<byte> community = rented ?? stackalloc byte[256];
        try
        {
            int cn = SnmpText.AdminString.GetBytes(m.Community, community);
            w.WriteOctetString(community[..cn]);
        }
        finally
        {
            // Returned on every path: an encoder fault must not leak the pooled array (ArrayPool's contract).
            if (rented is not null) ArrayPool<byte>.Shared.Return(rented, clearArray: true);
        }
        w.WriteSignedInteger((long)m.Version);
        w.WriteHeader(AsnIdentifiers.Sequence, w.Length - mark);
    }

    /// <inheritdoc/>
    public SnmpMessage Parse(ReadOnlyMemory<byte> datagram)
    {
        var reader = new BerReader(datagram.Span);
        BerReader msg = reader.ReadConstructed(AsnIdentifiers.Sequence);

        SnmpVersion version = PduCodec.ReadVersion(ref msg);

        AsnTag cTag = msg.ReadTlv(out ReadOnlySpan<byte> cContent);
        if (cTag.Value != AsnIdentifiers.OctetString) throw new BerException("message: expected a community OCTET STRING");
        string community = SnmpText.DecodeIdentity(cContent, "community");

        if (!msg.TryReadHeader(out AsnTag pduTag, out int pduLen)) throw new BerException("message: missing PDU");
        PduCodec.RequireEnd(reader);
        if (version == SnmpVersion.V1 ? pduTag.Value > AsnIdentifiers.TrapV1 : pduTag.Value == AsnIdentifiers.TrapV1)
            throw new BerException($"unexpected PDU {pduTag} for {version}");
        Pdu pdu = pduTag.Value == AsnIdentifiers.TrapV1
            ? TrapV1Translation.ToV2(PduCodec.ReadTrapV1(msg.ReadContent(pduLen)))
            : PduCodec.ReadPdu(pduTag, msg.ReadContent(pduLen));

        PduCodec.RequireEnd(msg);
        return new SnmpMessage { Version = version, Community = community, Pdu = pdu };
    }

    /// <inheritdoc/>
    public bool TryPeekVersion(ReadOnlyMemory<byte> datagram, out SnmpVersion version)
    {
        version = default;
        try
        {
            var reader = new BerReader(datagram.Span);
            BerReader message = reader.ReadConstructed(AsnIdentifiers.Sequence);
            long declared = PduCodec.ReadInteger(ref message);

            if (declared is not (0 or 1 or 3)) return false;

            version = (SnmpVersion)(byte)declared;
            return true;
        }
        catch (BerException)
        {
            return false;
        }
    }

    /// <inheritdoc/>
    public bool TryPeekRequestId(ReadOnlyMemory<byte> datagram, out int requestId)
    {
        requestId = 0;
        try
        {
            var reader = new BerReader(datagram.Span); // span-native zero-copy reader
            BerReader msg = reader.ReadConstructed(AsnIdentifiers.Sequence);
            long version = PduCodec.ReadInteger(ref msg);
            long id;
            if (version == 3)
            {
                // v3 replies correlate by msgID (the PDU request-id may be encrypted): it is the first
                // field of msgGlobalData.
                BerReader header = msg.ReadConstructed(AsnIdentifiers.Sequence);
                id = PduCodec.ReadInteger(ref header);
            }
            else
            {
                msg.ReadTlv(out _);              // community
                if (!msg.TryReadHeader(out _, out int pduLen)) return false;
                BerReader pdu = new(msg.ReadContent(pduLen));
                id = PduCodec.ReadInteger(ref pdu);
            }
            if (id is < int.MinValue or > int.MaxValue) return false;
            requestId = (int)id;
            return true;
        }
        catch (BerException)
        {
            return false;
        }
    }
}

/// <summary>
/// Shared PDU (de)serialization — the operation body common to a v1/v2c message and a v3 scopedPDU,
/// so both message codecs encode a PDU byte-identically.
/// </summary>
internal static class PduCodec
{
    public static void WritePdu(ref BerWriter w, Pdu pdu)
    {
        int mark = w.Length;
        IReadOnlyList<Varbind> vars = pdu.Varbinds;
        int vblMark = w.Length;
        for (int i = vars.Count - 1; i >= 0; i--)                 // reverse: tail-first encoding
        {
            Varbind v = vars[i];
            VarbindCodec.Encode(ref w, in v);
        }
        w.WriteHeader(AsnIdentifiers.Sequence, w.Length - vblMark);
        w.WriteSignedInteger(pdu.ErrorIndex);
        w.WriteSignedInteger(pdu.ErrorStatus);
        w.WriteSignedInteger(pdu.RequestId);
        w.WriteHeader((byte)pdu.Type, w.Length - mark);
    }

    public static void WriteTrapV1(ref BerWriter w, in TrapV1Translation.V1Fields fields)
    {
        int mark = w.Length;
        IReadOnlyList<Varbind> vars = fields.Varbinds;
        int vblMark = w.Length;
        for (int i = vars.Count - 1; i >= 0; i--)                 // reverse: tail-first encoding
        {
            Varbind v = vars[i];
            VarbindCodec.Encode(ref w, in v);
        }
        w.WriteHeader(AsnIdentifiers.Sequence, w.Length - vblMark);
        w.WriteUnsignedInteger(fields.Timestamp, AsnIdentifiers.TimeTicks);
        w.WriteSignedInteger(fields.Specific);
        w.WriteSignedInteger(fields.Generic);
        Span<byte> addr = stackalloc byte[4];
        fields.AgentAddr.TryWriteBytes(addr, out _);
        w.WriteOctetString(addr, AsnIdentifiers.IpAddress);
        w.WriteOid(fields.Enterprise.Arcs);
        w.WriteHeader(AsnIdentifiers.TrapV1, w.Length - mark);
    }

    public static TrapV1Translation.V1Fields ReadTrapV1(ReadOnlySpan<byte> content)
    {
        var pdu = new BerReader(content);
        AsnTag eTag = pdu.ReadTlv(out ReadOnlySpan<byte> eContent);
        if (eTag.Value != AsnIdentifiers.ObjectIdentifier) throw new BerException("Trap-PDU: expected enterprise OID");
        // MaxOidArcs, never the attacker-controlled content length: an OID sized by the datagram would be an
        // uncatchable stack overflow (the same bound the scalar OID decodes above use). DecodeOid throws
        // BerException past that many arcs — a decode error the inbound path already drops.
        Span<uint> arcs = stackalloc uint[BerReader.MaxOidArcs];
        int n = BerReader.DecodeOid(eContent, arcs);
        var enterprise = Oid.Wrap(arcs[..n].ToArray());
        AsnTag aTag = pdu.ReadTlv(out ReadOnlySpan<byte> aContent);
        if (aTag.Value != AsnIdentifiers.IpAddress || aContent.Length != 4) throw new BerException("Trap-PDU: expected a 4-octet agent-addr");
        var agentAddr = new System.Net.IPAddress(aContent);
        int generic = ReadInt32(ref pdu);
        int specific = ReadInt32(ref pdu);
        if (generic is < 0 or > 6 || specific < 0) throw new BerException("invalid trap number");
        ulong ticks = BerReader.DecodeUnsignedInteger(ReadField(ref pdu, AsnIdentifiers.TimeTicks));
        if (ticks > uint.MaxValue) throw new BerException("trap timestamp exceeds 32 bits");
        uint timestamp = (uint)ticks;
        BerReader vbl = pdu.ReadConstructed(AsnIdentifiers.Sequence);
        RequireEnd(pdu);
        var variables = new List<Varbind>();
        while (!vbl.IsEmpty) variables.Add(VarbindCodec.Decode(ref vbl));
        return new TrapV1Translation.V1Fields(enterprise, agentAddr, generic, specific, timestamp, variables);
    }

    public static Pdu ReadPdu(AsnTag pduTag, ReadOnlySpan<byte> content)
    {
        if (!Enum.IsDefined((PduType)pduTag.Value)) throw new BerException($"unknown PDU tag {pduTag}");
        var pdu = new BerReader(content);
        int requestId = ReadInt32(ref pdu);
        int errorStatus = ReadInt32(ref pdu);
        int errorIndex = ReadInt32(ref pdu);
        BerReader vbl = pdu.ReadConstructed(AsnIdentifiers.Sequence);
        RequireEnd(pdu);
        var variables = new List<Varbind>();
        while (!vbl.IsEmpty) variables.Add(VarbindCodec.Decode(ref vbl));
        return new Pdu
        {
            Type = (PduType)pduTag.Value,
            RequestId = requestId,
            ErrorStatus = errorStatus,
            ErrorIndex = errorIndex,
            Varbinds = variables,
        };
    }

    internal static void RequireEnd(BerReader reader)
    {
        if (!reader.IsEmpty) throw new BerException("trailing data after the last field");
    }

    internal static ReadOnlySpan<byte> ReadField(ref BerReader reader, byte expected = AsnIdentifiers.OctetString)
    {
        AsnTag tag = reader.ReadTlv(out ReadOnlySpan<byte> content);
        if (tag.Value != expected) throw new BerException($"expected tag {expected:X2}, got {tag}");
        return content;
    }

    public static long ReadInteger(ref BerReader r)
    {
        AsnTag t = r.ReadTlv(out ReadOnlySpan<byte> c);
        if (t.Value != AsnIdentifiers.Integer) throw new BerException($"expected INTEGER, got {t}");
        return BerReader.DecodeSignedInteger(c);
    }

    /// <summary>
    /// The version of a community message, validated against the two versions that have one. SnmpVersion is
    /// byte-backed, so an unchecked cast from the wire's INTEGER both TRUNCATES and admits nonsense: version
    /// 256 arrived as V1 and 257 as V2c, and any other value (7, say) reached the listener, which reads
    /// securityModel from the version — so an unauthenticated field nobody checked chose the access-control
    /// model. RFC 3584 §3 says an unsupported version is discarded; throwing here is how this codec discards.
    /// <para>
    /// Version 3 is discarded with the rest. An SNMPv3 message is RFC 3412 §6's envelope, which
    /// <see cref="V3Codec"/> opens and this codec cannot; a community message that merely says 3 is neither,
    /// and parsing it handed a listener a message at the version whose principals arrive authenticated,
    /// carrying a community nothing had checked.
    /// </para>
    /// </summary>
    public static SnmpVersion ReadVersion(ref BerReader r) => ReadInteger(ref r) switch
    {
        0 => SnmpVersion.V1,
        1 => SnmpVersion.V2c,
        3 => throw new BerException("version 3 is not a community message: an SNMPv3 message is the USM codec's to open (RFC 3412 §6)"),
        long other => throw new BerException($"unsupported SNMP version {other}"),
    };

    // A malformed datagram can encode request-id/error-status/error-index outside Int32; reject it as a
    // BerException (the codec's contract) rather than letting a checked cast throw OverflowException.
    public static int ReadInt32(ref BerReader r)
    {
        long value = ReadInteger(ref r);
        if (value is < int.MinValue or > int.MaxValue) throw new BerException("INTEGER out of Int32 range");
        return (int)value;
    }
}
