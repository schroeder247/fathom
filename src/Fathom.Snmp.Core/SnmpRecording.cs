// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using System.Net;
using System.Text;
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>A device recorded, and played back</b>, in snmpsim's <c>.snmprec</c> format: one variable a line,
/// <c>OID|TAG|VALUE</c>, the tag the value's BER type number (<c>2</c> INTEGER, <c>4</c> OCTET STRING, <c>6</c> OBJECT
/// IDENTIFIER, <c>64</c> IpAddress, <c>65</c> Counter32, <c>66</c> Gauge32, <c>67</c> TimeTicks, <c>68</c> Opaque,
/// <c>70</c> Counter64, <c>5</c> NULL), an <c>x</c> after it when the value is hex. The format snmpsim answers from and
/// LibreNMS keeps a thousand devices in, so a recording made here plays there and one made there plays here.
/// </summary>
/// <remarks>
/// A snapshot of a real agent (<c>SnmpSnapshot.GetAsync</c>)
/// written with <see cref="WriteSnmprec"/> is a fixture: read back with <see cref="ReadSnmprec"/> and served
/// (<see cref="SnmpServe.Serve(SnmpVariableSet, IPEndPoint?, string?, string?, ISnmpCodec?, Microsoft.Extensions.Logging.ILogger?)"/>),
/// it answers as the device did. snmpsim's variation modules (a tag such as <c>2:numeric</c>) make values move; a
/// recording is a still picture, so a line that names one is refused, naming the line.
/// </remarks>
public static class SnmpRecording
{
    /// <summary>Write <paramref name="set"/> as <c>.snmprec</c>, in OID order; exceptions (<c>noSuchObject</c>) are not variables and are left out.</summary>
    /// <param name="set">What was read.</param>
    /// <param name="writer">Where to write.</param>
    public static void WriteSnmprec(this SnmpVariableSet set, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(set);
        ArgumentNullException.ThrowIfNull(writer);
        foreach ((Oid oid, SnmpValue value) in set.OrderBy(pair => pair.Key))
        {
            if (value.IsException) continue;
            (string tag, string text) = Encode(value);
            writer.Write(oid.ToString());
            writer.Write('|');
            writer.Write(tag);
            writer.Write('|');
            writer.Write(text);
            writer.Write('\n');
        }
    }

    /// <summary>Read a <c>.snmprec</c> recording as the variables it holds.</summary>
    /// <param name="reader">The recording.</param>
    /// <param name="mib">How to name the OIDs; the standard corpus by default.</param>
    /// <exception cref="FormatException">A line is not <c>OID|TAG|VALUE</c>, names a tag that is not a type, a variation module, or an object an earlier line holds; the message names the line.</exception>
    public static SnmpVariableSet ReadSnmprec(TextReader reader, SnmpMib? mib = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var varbinds = new List<Varbind>();
        var recorded = new Dictionary<Oid, int>();
        int number = 0;
        while (reader.ReadLine() is { } line)
        {
            number++;
            if (line.Length == 0 || line[0] == '#') continue;
            string[] fields = line.Split('|', 3);
            if (fields.Length != 3 || !Oid.TryParse(fields[0].TrimStart('.'), out Oid oid))
                throw new FormatException($"line {number} is not OID|TAG|VALUE: '{Trimmed(line)}'");
            // One value to an object: which of two was meant is the recording's to say, not a guess here (beta PSB-009).
            if (!recorded.TryAdd(oid, number))
                throw new FormatException($"line {number} records {oid} again: line {recorded[oid]} already holds its value");
            string tag = fields[1];
            if (tag.Contains(':', StringComparison.Ordinal))
                throw new FormatException($"line {number} names a snmpsim variation module ('{tag}'): a recording here is a still picture, and its values do not move");
            bool hex = tag is [.., 'x'];
            if (!int.TryParse(hex ? tag[..^1] : tag, NumberStyles.None, CultureInfo.InvariantCulture, out int type))
                throw new FormatException($"line {number} has a tag that is not a BER type number: '{tag}'");
            try { varbinds.Add(new Varbind(oid, Decode(type, hex, fields[2]))); }
            catch (Exception bad) when (bad is FormatException or OverflowException or ArgumentException)
            {
                throw new FormatException($"line {number} ({oid}, tag {tag}) has a value its type cannot hold: '{Trimmed(fields[2])}'", bad);
            }
        }

        return SnmpVariableSet.From(varbinds, mib);
    }

    /// <summary>Write <paramref name="set"/> to a <c>.snmprec</c> file.</summary>
    /// <param name="set">What was read.</param>
    /// <param name="path">The file; replaced if it exists.</param>
    public static void SaveSnmprec(this SnmpVariableSet set, string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        using var writer = new StreamWriter(path, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        set.WriteSnmprec(writer);
    }

    /// <summary>Read a <c>.snmprec</c> file.</summary>
    /// <param name="path">The file.</param>
    /// <param name="mib">How to name the OIDs; the standard corpus by default.</param>
    public static SnmpVariableSet LoadSnmprec(string path, SnmpMib? mib = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        using var reader = new StreamReader(path);
        return ReadSnmprec(reader, mib);
    }

    private static (string Tag, string Text) Encode(SnmpValue value) => value.Type switch
    {
        SmiType.Integer => ("2", value.As<long>().ToString(CultureInfo.InvariantCulture)),
        SmiType.OctetString => Printable(value.As<byte[]>()) is { } text ? ("4", text) : ("4x", Convert.ToHexStringLower(value.As<byte[]>())),
        SmiType.Null => ("5", string.Empty),
        SmiType.ObjectIdentifier => ("6", value.As<Oid>().ToString()),
        SmiType.IpAddress => ("64", new IPAddress(value.As<byte[]>()).ToString()),
        SmiType.Counter32 => ("65", value.As<uint>().ToString(CultureInfo.InvariantCulture)),
        SmiType.Gauge32 => ("66", value.As<uint>().ToString(CultureInfo.InvariantCulture)),
        SmiType.TimeTicks => ("67", value.As<uint>().ToString(CultureInfo.InvariantCulture)),
        SmiType.Opaque => ("68x", Convert.ToHexStringLower(value.As<byte[]>())),
        SmiType.Counter64 => ("70", value.As<ulong>().ToString(CultureInfo.InvariantCulture)),
        _ => throw new ArgumentOutOfRangeException(nameof(value), value.Type, "not a type a recording holds"),
    };

    // A line is read through the bounds a datagram is (RFC 2578 §7.1): an INTEGER is Integer32, an IpAddress four
    // octets. What a recording holds is served, and a value outside them is one no manager's decoder accepts.
    private static SnmpValue Decode(int type, bool hex, string text) => type switch
    {
        2 => SnmpValue.Integer(int.Parse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture)),
        4 => SnmpValue.OctetString(hex ? Convert.FromHexString(text) : Encoding.UTF8.GetBytes(text)),
        5 => SnmpValue.Null,
        6 => SnmpValue.ObjectIdentifier(Oid.Parse(text.TrimStart('.'))),
        64 => SnmpValue.IpAddress(hex ? new IPAddress(Convert.FromHexString(text)) : IpAddress.Parse(text, CultureInfo.InvariantCulture).ToIPAddress()),
        65 => SnmpValue.Counter32(uint.Parse(text, CultureInfo.InvariantCulture)),
        66 => SnmpValue.Gauge32(uint.Parse(text, CultureInfo.InvariantCulture)),
        67 => SnmpValue.TimeTicks(uint.Parse(text, CultureInfo.InvariantCulture)),
        68 => SnmpValue.Opaque(hex ? Convert.FromHexString(text) : Encoding.UTF8.GetBytes(text)),
        70 => SnmpValue.Counter64(ulong.Parse(text, CultureInfo.InvariantCulture)),
        _ => throw new FormatException($"tag {type} is not a type a recording holds"),
    };

    // Text that reads back as itself: printable ASCII, so a line never carries a newline or a byte an editor mangles.
    private static string? Printable(byte[] bytes)
        => bytes.All(b => b is >= 0x20 and < 0x7F) ? Encoding.ASCII.GetString(bytes) : null;

    private static string Trimmed(string text) => text.Length > 80 ? text[..80] + "..." : text;
}
