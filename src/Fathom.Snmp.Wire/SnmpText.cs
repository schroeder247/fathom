// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Fathom.Snmp;

/// <summary>
/// How SNMP text becomes bytes and back — the one place that decides, because the decision differs by
/// <i>what the text is</i> and getting that wrong is a security defect rather than a display one.
/// <para>
/// RFC 3411 defines <c>SnmpAdminString</c> as UTF-8, and RFC 3584 §2.1 makes a v1/v2c community the same
/// security name a v3 <c>msgUserName</c> occupies. So identities and values are both UTF-8 — but they
/// differ on what to do with octets that are not valid UTF-8, and that difference is the whole reason this
/// type exists rather than a constant.
/// </para>
/// </summary>
/// <remarks>
/// Before this, the rule was restated at twenty-eight call sites as a choice of <c>Encoding</c>, which is
/// how they came to disagree: the v3 user name decoded strictly with the reasoning written beside it, and
/// the community — the same security name — decoded leniently, so two distinct wire communities arrived as
/// one string and an agent would admit either as the other. A rule every caller must restate is a rule that
/// will eventually be restated wrong.
/// </remarks>
public static partial class SnmpText
{
    /// <summary>
    /// An identity: a community, a USM user name, a context name — anything a decision is made <i>about</i>.
    /// <b>Strict</b>: octets that are not valid UTF-8 throw rather than decode.
    /// <para>
    /// Lenient decoding replaces every undecodable byte with U+FFFD, which means distinct wire identities
    /// collapse onto one string — <c>A0 A1</c> and <c>A2 A3</c> both become two replacement characters and
    /// compare equal. An agent configured with one would then admit a caller presenting the other. A name
    /// that is not valid UTF-8 is not a name we have, and refusing the datagram is the only answer that
    /// cannot be wrong.
    /// </para>
    /// </summary>
    public static Encoding AdminString { get; } = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// A value an agent reports: <c>sysDescr</c>, <c>ifAlias</c>, any OCTET STRING being read as text.
    /// <b>Lenient</b>: undecodable octets become U+FFFD rather than throwing.
    /// <para>
    /// The opposite trade, for the opposite reason. An OCTET STRING is bytes and need not be text at all — a
    /// MAC address, an opaque blob — so throwing would make reading a value a hazard, and nothing is decided
    /// on the basis of a description. Use <see cref="SnmpValue.AsBytes"/> where the octets are not text, and
    /// <see cref="SnmpValue.ToString()"/> where you want the hex rendering that valid-UTF-8 detection picks.
    /// </para>
    /// </summary>
    public static Encoding Value { get; } = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false);

    /// <summary>
    /// Decode an identity, turning an invalid encoding into the decode failure the rest of the stack already
    /// understands — <see cref="Asn.BerException"/>, which every inbound path treats as "undecodable
    /// datagram, drop it". Without this the raw <see cref="DecoderFallbackException"/> escapes as an
    /// argument error, which is neither what happened nor something a caller's filter catches.
    /// </summary>
    /// <param name="octets">The wire octets.</param>
    /// <param name="what">What is being decoded, for the message — "community", "user name".</param>
    public static string DecodeIdentity(ReadOnlySpan<byte> octets, string what)
    {
        // A predicate, not a caught exception. System.Text.Unicode.Utf8.IsValid answers the question directly
        // and allocates nothing, so a malformed identity on the PRE-AUTHENTICATION path costs a scan rather
        // than a throw/catch -- and the refusal is a BerException from the start, never a DecoderFallbackException
        // that escaped a decode routine and reached a receive loop written to catch decode errors (A10).
        if (!System.Text.Unicode.Utf8.IsValid(octets))
            throw new Asn.BerException($"{what} is not valid UTF-8 (RFC 3411 SnmpAdminString): 0x{Convert.ToHexString(octets)}");

        return AdminString.GetString(octets);
    }

    /// <summary>
    /// <b>A device's text, made safe to show.</b> A string from a device is its bytes, and anybody can send a trap: written to
    /// a terminal as it came, one clears the screen, renames the window or prints a line that looks like the tool's own. This is
    /// the text with its control characters (C0, DEL and C1)
    /// as escapes: <c>\x1B</c>, <c>\r</c>, <c>\n</c>, and with the characters that change the direction text is laid out in
    /// (<c>\u202E</c>, the right-to-left override, and its kind), which show a name as another one (beta PSB-014). A tab stays. For a view, never for the value: escaped, it is no longer what the device holds.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="keepLines">Leave line breaks as they are, for text that is shown over several lines.</param>
    public static string Escape(string text, bool keepLines = false)
    {
        ArgumentNullException.ThrowIfNull(text);
        return (keepLines ? ControlsWithinLines() : Controls()).Replace(text, static control => control.Value switch
        {
            "\r" => "\\r",
            "\n" => "\\n",
            [var narrow and <= '\u00FF'] => string.Create(CultureInfo.InvariantCulture, $"\\x{(int)narrow:X2}"),
            { } other => string.Create(CultureInfo.InvariantCulture, $"\\u{(int)other[0]:X4}"),
        });
    }

    // The controls, and Unicode's bidirectional ones (UAX #9 §2: the embeddings, overrides and isolates; a mark moves nothing by itself, and Hebrew and Arabic text uses them).
    [GeneratedRegex(@"[\p{Cc}\u202A-\u202E\u2066-\u2069-[\t]]")]
    private static partial Regex Controls();

    [GeneratedRegex(@"\r(?!\n)|[\p{Cc}\u202A-\u202E\u2066-\u2069-[\t\r\n]]")]
    private static partial Regex ControlsWithinLines();
}
