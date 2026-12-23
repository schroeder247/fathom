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
    /// <summary>The duration a value written with a unit means, or <see langword="null"/> when it is not one.</summary>
    /// <param name="text">The value as written.</param>
    /// <param name="orZero">Whether <c>0s</c> is one too: where no wait at all is a thing to say, and not a mistyped cadence.</param>
    /// <remarks>
    /// Only the suffixed forms and the binder's own <c>hh:mm:ss</c>: a bare number is a count as readily as a
    /// duration, and guessing which would make <c>Retries: 30</c> and <c>Interval: 30</c> the same kind of thing.
    /// </remarks>
    public static TimeSpan? TryParse(string? text, bool orZero = false)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        text = text.Trim();
        // `ms` before `s`: a timeout under a second is written `500ms`, and read as `500m` + `s` it was refused.
        int unit = text.EndsWith("ms", StringComparison.Ordinal) ? 2 : 1;
        if (text.Length > unit && char.IsDigit(text[0]) && text[^1] is 's' or 'm' or 'h' or 'd'
            && double.TryParse(text[..^unit], NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && (value > 0 || (orZero && value == 0)))
        {
            return unit == 2 ? TimeSpan.FromMilliseconds(value) : text[^1] switch
            {
                's' => TimeSpan.FromSeconds(value),
                'm' => TimeSpan.FromMinutes(value),
                'h' => TimeSpan.FromHours(value),
                _ => TimeSpan.FromDays(value),
            };
        }

        // The binder's own text is hh:mm:ss, with its colons. TimeSpan.Parse also takes a bare "5", as five days:
        // the reading no operator means, and the one the remark above rules out.
        return text.Contains(':', StringComparison.Ordinal) && TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out TimeSpan parsed) && (parsed > TimeSpan.Zero || (orZero && parsed == TimeSpan.Zero))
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
