// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Buffers;
using System.Text.Unicode;

namespace Fathom.Snmp;

/// <summary>
/// UTF-8 text for the wire's values: what their <see cref="IUtf8SpanParsable{TSelf}"/> and <see cref="IUtf8SpanFormattable"/>
/// members stand on, over the one UTF-16 parser and formatter each type already has.
/// </summary>
/// <remarks>
/// <para>
/// <b>One parser, two encodings.</b> A UTF-8 parse transcodes with <see cref="Utf8.ToUtf16"/> and hands the characters
/// to the type's own <see cref="ISpanParsable{TSelf}"/>, so the two can never accept different text. The BCL's numbers
/// parse UTF-8 natively, but the SMI types' rules are their own -- <see cref="TimeTicks"/> takes a tick count or a
/// <see cref="TimeSpan"/>, <see cref="IpAddress"/> only IPv4, an <see cref="Oid"/> no empty arc -- and a second copy of
/// each rule is the drift CONVENTIONS §0a exists to prevent. A type whose formatting the BCL already does in UTF-8 (the
/// numbers, <see cref="TimeSpan"/>, <see cref="System.Net.IPAddress"/>) calls it directly; this formats the rest.
/// </para>
/// <para>
/// Text that fits <see cref="StackChars"/> characters never allocates; longer text (a long octet string) rents from
/// <see cref="ArrayPool{T}.Shared"/>, as the BCL's own formatting does.
/// </para>
/// </remarks>
internal static class Utf8Text
{
    private const int StackChars = 256;

    /// <summary>Parse UTF-8 text with the type's own character parser; invalid UTF-8 is a failed parse.</summary>
    public static bool TryParse<T>(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider, [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out T result)
        where T : ISpanParsable<T>
    {
        char[]? rented = null;
        Span<char> chars = utf8Text.Length <= StackChars ? stackalloc char[StackChars] : (rented = ArrayPool<char>.Shared.Rent(utf8Text.Length));
        try
        {
            if (Utf8.ToUtf16(utf8Text, chars, out _, out int written, replaceInvalidSequences: false) == OperationStatus.Done)
                return T.TryParse(chars[..written], provider, out result);
            result = default;
            return false;
        }
        finally
        {
            if (rented is not null) ArrayPool<char>.Shared.Return(rented);
        }
    }

    /// <summary>Parse UTF-8 text with the type's own character parser, throwing what it throws.</summary>
    /// <exception cref="FormatException">The text is not valid UTF-8, or not valid for the type.</exception>
    public static T Parse<T>(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider)
        where T : ISpanParsable<T>
    {
        char[]? rented = null;
        Span<char> chars = utf8Text.Length <= StackChars ? stackalloc char[StackChars] : (rented = ArrayPool<char>.Shared.Rent(utf8Text.Length));
        try
        {
            if (Utf8.ToUtf16(utf8Text, chars, out _, out int written, replaceInvalidSequences: false) != OperationStatus.Done)
                throw new FormatException($"the text is not valid UTF-8, so it is not a {typeof(T).Name}");
            return T.Parse(chars[..written], provider);
        }
        finally
        {
            if (rented is not null) ArrayPool<char>.Shared.Return(rented);
        }
    }

    /// <summary>Format with the type's own character formatter, then transcode into the UTF-8 destination.</summary>
    public static bool TryFormat<T>(T value, Span<byte> utf8Destination, out int bytesWritten, ReadOnlySpan<char> format, IFormatProvider? provider)
        where T : ISpanFormattable
    {
        char[]? rented = null;
        Span<char> chars = stackalloc char[StackChars];
        try
        {
            int charsWritten;
            while (!value.TryFormat(chars, out charsWritten, format, provider))
            {
                int larger = chars.Length * 2;
                if (rented is not null) ArrayPool<char>.Shared.Return(rented);
                chars = rented = ArrayPool<char>.Shared.Rent(larger);
            }

            if (Utf8.FromUtf16(chars[..charsWritten], utf8Destination, out _, out bytesWritten) == OperationStatus.Done) return true;
            bytesWritten = 0;
            return false;
        }
        finally
        {
            if (rented is not null) ArrayPool<char>.Shared.Return(rented);
        }
    }
}
