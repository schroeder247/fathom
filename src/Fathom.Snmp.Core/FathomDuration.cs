// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Globalization;

namespace Fathom;

/// <summary>
/// <b>A duration the way an operator writes one.</b> <c>500ms</c>, <c>30s</c>, <c>5m</c>, <c>1h</c>, <c>2d</c> — and
/// <c>00:00:30</c>, which is what the configuration binder reads. One rule in one place, because the shell,
/// a directory and a file all take durations from people and all have to agree what <c>5m</c> means.
/// </summary>
public static class FathomDuration
{
    /// <summary>
    /// A bare number of seconds as a duration — the shell's and the command line's form, where a configuration takes
    /// none — or <see langword="null"/> when no duration holds it: not a finite number, or past what a
    /// <see cref="TimeSpan"/> can say (<c>1e300</c>, <c>Infinity</c>), which <see cref="TimeSpan.FromSeconds(double)"/> would throw on.
    /// </summary>
    /// <param name="seconds">The number.</param>
    public static TimeSpan? FromSeconds(double seconds)
        => double.IsFinite(seconds) && Math.Abs(seconds) < TimeSpan.MaxValue.TotalSeconds ? TimeSpan.FromSeconds(seconds) : null;

    /// <summary>The duration a value written with a unit means, or <see langword="null"/> when it is not one.</summary>
    /// <param name="text">The value as written.</param>
    /// <remarks>
    /// Only the suffixed forms and the binder's own <c>hh:mm:ss</c>: a bare number is a count as readily as a
    /// duration, and guessing which would make <c>Retries: 30</c> and <c>Interval: 30</c> the same kind of thing.
    /// </remarks>
    public static TimeSpan? TryParse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        text = text.Trim();
        // `ms` before `s`: a timeout under a second is written `500ms`, and read as `500m` + `s` it was refused.
        int unit = text.EndsWith("ms", StringComparison.Ordinal) ? 2 : 1;
        if (text.Length > unit && char.IsDigit(text[0]) && text[^1] is 's' or 'm' or 'h' or 'd'
            && double.TryParse(text[..^unit], NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && value > 0)
        {
            // A value no TimeSpan holds (99999999999d) is no duration: refused as any other text is, never thrown.
            double milliseconds = value * (unit == 2 ? 1 : text[^1] switch { 's' => 1_000d, 'm' => 60_000d, 'h' => 3_600_000d, _ => 86_400_000d });
            return double.IsFinite(milliseconds) && milliseconds < TimeSpan.MaxValue.TotalMilliseconds ? TimeSpan.FromMilliseconds(milliseconds) : null;
        }

        // The binder's own text is hh:mm:ss, with its colons. TimeSpan.Parse also takes a bare "5", as five days:
        // the reading no operator means, and the one the remark above rules out.
        return text.Contains(':', StringComparison.Ordinal) && TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out TimeSpan parsed) && parsed > TimeSpan.Zero
            ? parsed
            : null;
    }

    /// <summary>
    /// The same value as the binder reads it (<c>00:00:30</c>), or <see langword="null"/> only when nothing
    /// was written at all. <b>A value that is present and not a duration comes back unchanged</b>, so the
    /// binder refuses it and names the key it came from.
    /// </summary>
    /// <param name="text">The value as written.</param>
    /// <remarks>
    /// This used to return <see langword="null"/> for anything it could not parse, which read as "no value"
    /// to every caller — so a directory entry or a file saying <c>Interval: 30sec</c> silently kept whatever
    /// the level above said, and the estate polled at a cadence nobody had written. A neighbouring word,
    /// <c>Version</c>, was refused by the binder with its key in the message; there is no reason for a
    /// mistyped duration to be quieter than a mistyped version, and every reason for it not to be. Saying
    /// nothing and saying something unreadable are different facts, and only the first means "inherit".
    /// </remarks>
    public static string? Normalized(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        return TryParse(text)?.ToString("c", CultureInfo.InvariantCulture) ?? text;
    }
}
