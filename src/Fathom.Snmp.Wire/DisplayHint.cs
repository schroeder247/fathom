// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using System.Numerics;
using System.Text;

namespace Fathom.Snmp;

/// <summary>
/// Renders SNMP values per a MIB object's DISPLAY-HINT (RFC 2579 §3.1) — the "how do I show this" the MIB
/// carries. An OCTET STRING hint like <c>1x:</c> renders bytes as <c>AA:BB:CC</c>, <c>255a</c> as ASCII
/// text, <c>2d.</c> as dotted decimals; an INTEGER hint like <c>d-2</c> renders a scaled decimal, <c>x</c>
/// as hex. This is what makes a MacAddress show as hex and a DisplayString as text.
/// </summary>
public static class DisplayHint
{
    // One octet-format specification (RFC 2579 §3.1): an optional '*' (the value's next octet repeats it), the octet
    // length, the display format, an optional separator, and with '*' an optional terminator after the last repetition.
    private readonly record struct OctetSpec(int Count, char Format, char Separator, bool Repeated = false, char Terminator = '\0');

    // A 64-bit integer has at most 20 digits, so a "d-N" past this is asking for a string of zeros sized by
    // whatever number a MIB file happened to contain. Beyond it the hint is not usable and the plain decimal
    // rendering is what a caller gets.
    private const int MaxScale = 64;

    /// <summary>Render an INTEGER per an integer DISPLAY-HINT (<c>d</c>, <c>d-N</c>, <c>x</c>, <c>o</c>, <c>b</c>).</summary>
    public static string FormatInteger(string? hint, long value)
    {
        if (string.IsNullOrEmpty(hint) || !IsIntegerHint(hint)) return value.ToString(CultureInfo.InvariantCulture);
        switch (hint[0])
        {
            // A negative value is its sign and magnitude, as net-snmp shows it: in two's complement, -1 under `x` was
            // FFFFFFFFFFFFFFFF, sixty-four bits of an INTEGER the agent sent as one byte.
            case 'x': return Signed(value, magnitude => magnitude.ToString("X", CultureInfo.InvariantCulture));
            case 'o': return Signed(value, magnitude => Convert.ToString((long)magnitude, 8));
            case 'b': return Signed(value, magnitude => Convert.ToString((long)magnitude, 2));
            case 'd':
                if (hint.Length > 2 && hint[1] == '-' && int.TryParse(hint[2..], CultureInfo.InvariantCulture, out int places)
                    && places is > 0 and <= MaxScale)
                    return Scaled(value, places);
                return value.ToString(CultureInfo.InvariantCulture);
            default: return value.ToString(CultureInfo.InvariantCulture);
        }
    }

    private static string Signed(long value, Func<ulong, string> digits)
        => value < 0 ? "-" + digits(unchecked((ulong)-(value + 1)) + 1) : digits((ulong)value);

    // RFC 2579 "d-N" puts an implied decimal point N places from the right. Done on the DIGITS rather than by
    // dividing: value / (decimal)Math.Pow(10, places) threw OverflowException for any N past decimal's range
    // (d-30 upwards), and went through a double — which is not exact for a long — well before that.
    private static string Scaled(long value, int places)
    {
        string digits = Math.Abs((decimal)value).ToString(CultureInfo.InvariantCulture);   // via decimal: long.MinValue has no positive long
        if (digits.Length <= places) digits = digits.PadLeft(places + 1, '0');
        return string.Concat(value < 0 ? "-" : string.Empty, digits.AsSpan(0, digits.Length - places), ".", digits.AsSpan(digits.Length - places));
    }

    /// <summary>Render an OCTET STRING per an octet DISPLAY-HINT (repeating octet-spec: count, format, separator).</summary>
    public static string FormatOctets(string? hint, ReadOnlySpan<byte> bytes)
    {
        List<OctetSpec> specs = ParseSpecs(hint);
        if (specs.Count == 0) return Utf8Text(bytes); // no hint → text

        var sb = new StringBuilder();
        int pos = 0, index = 0;

        // RFC 2579 §3.1 writes the separator *after* the group it belongs to, so the character between two
        // groups is the one declared by the group on its LEFT. Carrying that group rather than indexing back
        // to it is the whole fix: the loop asked `specs[index].Separator` -- the separator of the group about
        // to be written -- which is right only while every spec declares the same one. `1x:` does, which is
        // why MAC addresses rendered correctly and this survived; `1d-1d` gave `12` for `1-2`, and DateAndTime
        // scattered its punctuation one group late.
        OctetSpec? previous = null;
        while (pos < bytes.Length)
        {
            OctetSpec spec = specs[index];
            if (spec.Count == 0 && !spec.Repeated && index == specs.Count - 1) break;
            if (previous is { Separator: not '\0' } left) sb.Append(left.Separator);
            if (spec.Repeated)
            {
                // '*': the next octet says how many times this spec applies; its groups are separated by the
                // separator, and the terminator (when there is one) follows the last instead (RFC 2579 §3.1).
                int times = bytes[pos++];
                for (int time = 0; time < times && pos < bytes.Length; time++)
                {
                    if (time > 0 && spec.Separator is not '\0') sb.Append(spec.Separator);
                    int length = Math.Min(spec.Count, bytes.Length - pos);
                    AppendGroup(sb, spec.Format, bytes.Slice(pos, length));
                    pos += length;
                }

                previous = spec.Terminator == '\0' ? spec : spec with { Separator = spec.Terminator };
            }
            else
            {
                int count = Math.Min(spec.Count, bytes.Length - pos);
                AppendGroup(sb, spec.Format, bytes.Slice(pos, count));
                pos += count;
                previous = spec;
            }

            index = index + 1 < specs.Count ? index + 1 : specs.Count - 1; // last spec repeats (e.g. 1x:)
        }
        return sb.ToString();
    }

    private static void AppendGroup(StringBuilder sb, char format, ReadOnlySpan<byte> group)
    {
        switch (format)
        {
            case 'x':
                sb.Append(Convert.ToHexString(group));   // uppercase, two chars per byte — identical to the old per-byte loop
                break;
            case 'd':
                sb.Append(new BigInteger(group, isUnsigned: true, isBigEndian: true).ToString(CultureInfo.InvariantCulture));
                break;
            case 'o':
                AppendOctal(sb, group);
                break;
            case 'a':
                sb.Append(Utf8Text(group));
                break;
            case 't':
                // RFC 2579's "t" format is explicitly UTF-8, which is what SnmpText.Value is — so 'a' and
                // 't' now differ only in what the MIB DECLARED, not in what this method does with the
                // octets. They were separate encodings before, which is how the same bytes rendered two
                // ways depending on a hint the device does not control.
                sb.Append(SnmpText.Value.GetString(group));
                break;
            default:
                sb.Append(Utf8Text(group));
                break;
        }
    }

    // A DISPLAY-HINT is data: it comes from whatever MIB file an operator imported, and this renderer is the
    // only thing standing between that file and a formatted value. So a hint it cannot trust is treated as no
    // hint at all — the object renders exactly as one that declared none. Half-applying a broken hint would be
    // a third behaviour nobody could predict, and the two ways the old parser went wrong were worse than
    // either: a repeat count of zero left FormatOctets unable to advance and it span forever, and a count too
    // large for Int32 threw OverflowException out of a method whose job is to render a string.
    private static List<OctetSpec> ParseSpecs(string? hint)
    {
        var specs = new List<OctetSpec>();
        if (string.IsNullOrEmpty(hint)) return specs;
        int i = 0;
        while (i < hint.Length)
        {
            bool repeated = hint[i] == '*';
            if (repeated) i++;                                                    // the value's next octet repeats this spec
            int start = i;
            while (i < hint.Length && char.IsDigit(hint[i])) i++;
            if (i == start || i == hint.Length || !ushort.TryParse(hint.AsSpan(start, i - start), NumberStyles.None, CultureInfo.InvariantCulture, out ushort count))
                return NoHint(specs);
            char format = hint[i++];
            if (format is not ('d' or 'x' or 'o' or 'a' or 't')) return NoHint(specs);   // RFC 2579 names five display formats; any other letter is not a hint
            char separator = '\0', terminator = '\0';
            if (i < hint.Length && !char.IsAsciiDigit(hint[i]) && hint[i] != '*') separator = hint[i++];
            if (repeated && i < hint.Length && !char.IsAsciiDigit(hint[i]) && hint[i] != '*') terminator = hint[i++];
            specs.Add(new OctetSpec(count, format, separator, repeated, terminator));
        }
        return specs;
    }

    /// <summary>
    /// <b>The octets text in a hint's form stands for</b> -- the inverse of <see cref="FormatOctets"/>, so a value an
    /// operator writes the way the screen showed it (<c>00:1A:2B:3C:4D:5E</c> under <c>1x:</c>) is the value it showed,
    /// not its characters. Each group is read by its format as the renderer wrote it (hexadecimal, decimal or octal
    /// digits into its octets, big-endian; text as UTF-8) and its separator expected after it; the last
    /// specification repeats for what remains, as RFC 2579 §3.1 has it on the way out.
    /// </summary>
    /// <param name="hint">The object's DISPLAY-HINT.</param>
    /// <param name="text">What the operator wrote.</param>
    /// <returns>The octets; the text's UTF-8 when there is no octet hint to apply.</returns>
    /// <exception cref="FormatException">The text is not in the hint's form, which the message names.</exception>
    public static byte[] ParseOctets(string? hint, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        List<OctetSpec> specs = ParseSpecs(hint);
        if (specs.Count == 0) return SnmpText.Value.GetBytes(text);

        var octets = new List<byte>();
        int at = 0, index = 0;
        while (at < text.Length)
        {
            OctetSpec spec = specs[index];
            // The group runs to its separator; with none, a text group is as many characters as it has octets and a
            // number is the run of digits its format takes.
            if (spec.Count == 0 && index == specs.Count - 1) throw new FormatException($"Zero-width final group in '{hint}'");
            int repeatAt = octets.Count;
            if (spec.Repeated) octets.Add(0);
            while (at < text.Length)
            {
                if (spec.Terminator != '\0' && text[at] == spec.Terminator) { at++; break; }
                if (spec.Repeated)
                {
                    if (octets[repeatAt] == byte.MaxValue) throw new FormatException($"Too many groups for '{hint}'");
                    octets[repeatAt]++;
                }

                int end = at;
                if (spec.Format is 'a' or 't')
                {
                    int remaining = spec.Count;
                    while (end < text.Length && remaining > 0 && text[end] != spec.Separator && text[end] != spec.Terminator)
                    {
                        if (!Rune.TryGetRuneAt(text, end, out Rune rune) || rune.Utf8SequenceLength > remaining)
                            throw new FormatException($"Character exceeds the octet width of '{hint}'");
                        remaining -= rune.Utf8SequenceLength;
                        end += rune.Utf16SequenceLength;
                    }
                    octets.AddRange(SnmpText.Value.GetBytes(text[at..end]));
                }
                else if (spec.Count > 0)
                {
                    end = Digits(text, at, spec.Format);
                    if (spec.Format == 'x' && spec.Separator == '\0') end = Math.Min(end, at + 2 * spec.Count);
                    ReadOnlySpan<char> group = text.AsSpan(at, end - at);
                    int radix = spec.Format switch { 'x' => 16, 'o' => 8, _ => 10 };
                    if (group.IsEmpty || !TryNumber(group, radix, spec.Count, out BigInteger number))
                        throw new FormatException($"'{text}' is not in the form of the DISPLAY-HINT '{hint}': '{group}' is not {spec.Count} octet(s) written {Written(spec.Format)}");
                    byte[] bytes = number.ToByteArray(isUnsigned: true, isBigEndian: true);
                    for (int pad = bytes.Length; pad < spec.Count; pad++) octets.Add(0);
                    octets.AddRange(bytes);
                }
                if (octets.Count > ushort.MaxValue) throw new FormatException("OCTET STRING exceeds 65535 octets");
                if (end == at && spec.Count > 0) throw new FormatException($"Missing group in '{hint}'");
                at = end;
                if (at == text.Length) break;
                if (spec.Terminator != '\0' && text[at] == spec.Terminator) { at++; break; }
                if (spec.Separator != '\0')
                {
                    if (text[at] != spec.Separator) throw new FormatException($"Expected '{spec.Separator}' for '{hint}'");
                    at++;
                }
                if (!spec.Repeated || spec.Count == 0) break;
            }

            index = index + 1 < specs.Count ? index + 1 : specs.Count - 1;
        }

        return [.. octets];

        static int Digits(string text, int from, char format)
        {
            int end = from;
            while (end < text.Length && (format switch { 'x' => char.IsAsciiHexDigit(text[end]), 'o' => text[end] is >= '0' and <= '7', _ => char.IsAsciiDigit(text[end]) })) end++;
            return end;
        }

        static bool TryNumber(ReadOnlySpan<char> digits, int radix, int width, out BigInteger number)
        {
            number = 0;
            foreach (char digit in digits)
            {
                int value = digit switch { >= '0' and <= '9' => digit - '0', >= 'a' and <= 'f' => digit - 'a' + 10, >= 'A' and <= 'F' => digit - 'A' + 10, _ => radix };
                if (value >= radix) return false;
                number = (number * radix) + value;
                if (number.GetByteCount(isUnsigned: true) > width) return false;
            }

            return true;
        }

        static string Written(char format) => format switch { 'x' => "in hexadecimal", 'o' => "in octal", _ => "in decimal" };
    }

    /// <summary>Whether <paramref name="hint"/> is an octet DISPLAY-HINT this renderer can apply.</summary>
    internal static bool IsOctetHint(string? hint) => ParseSpecs(hint).Count > 0;

    // An integer-format hint (RFC 2579 §3.1): d, d-N, x, o or b, and nothing after it.
    internal static bool IsIntegerHint(string? hint)
        => hint is "d" or "x" or "o" or "b"
        || (hint is { Length: > 2 } && hint.StartsWith("d-", StringComparison.Ordinal) && hint.AsSpan(2).IndexOfAnyExceptInRange('0', '9') < 0);

    private static List<OctetSpec> NoHint(List<OctetSpec> specs)
    {
        specs.Clear();
        return specs;
    }

    private static void AppendOctal(StringBuilder output, ReadOnlySpan<byte> bytes)
    {
        int width = (bytes.Length * 8) % 3;
        if (width == 0) width = 3;
        int pending = 0, digit = 0, start = output.Length;
        foreach (byte value in bytes)
        {
            for (int shift = 7; shift >= 0; shift--)
            {
                digit = (digit << 1) | ((value >> shift) & 1);
                if (++pending != width) continue;
                if (digit != 0 || output.Length > start) output.Append((char)('0' + digit));
                pending = digit = 0;
                width = 3;
            }
        }
        if (output.Length == start) output.Append('0');
    }

    // RFC 2579's "a" format says the octets are ASCII. SnmpText.Value is UTF-8, a superset, so conforming
    // data renders identically and the device that put an umlaut in an ifAlias renders as itself.
    private static string Utf8Text(ReadOnlySpan<byte> bytes) => SnmpText.Value.GetString(bytes);
}
