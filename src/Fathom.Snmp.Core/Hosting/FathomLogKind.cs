// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0

namespace Fathom;

/// <summary>
/// <b>The kinds of thing Fathom logs</b>, each its own category prefix so a policy can speak to one of them at
/// one place in the tree: <c>Fathom.{Kind}.{path}</c>, where the path is the tree's own —
/// <c>lab.east.dc-a.core-1</c>. A filter rule on <c>Fathom.Wire.lab.east</c> is every datagram under that
/// scope; one on <c>Fathom.Rules.lab.east.dc-a.core-1</c> is that target's custom rules and nothing else.
/// </summary>
public static class FathomLogKind
{
    /// <summary>What a node read or observed, and how it went (events 10xx).</summary>
    public const string Reads = "Reads";

    /// <summary>A poll's ticks: what failed, what was skipped (events 10xx).</summary>
    public const string Polls = "Polls";

    /// <summary>The wire: PDUs out and in, varbinds, timeouts, retransmits, unmatched replies (events 11xx, 13xx).</summary>
    public const string Wire = "Wire";

    /// <summary>What a policy's own rules said about the samples that matched them (event 1010).</summary>
    public const string Rules = "Rules";

    /// <summary>Every kind, for a policy that speaks to all of them at once.</summary>
    public static IReadOnlyList<string> All { get; } = [Reads, Polls, Wire, Rules];

    /// <summary>The category for <paramref name="kind"/> at <paramref name="path"/>: <c>Fathom.{kind}.{path}</c>, or <c>Fathom.{kind}</c> with no path.</summary>
    /// <param name="kind">One of the kinds above.</param>
    /// <param name="path">The tree path, dotted, or <see langword="null"/> for something outside the tree.</param>
    public static string Category(string kind, string? path)
        => string.IsNullOrEmpty(path) ? $"Fathom.{kind}" : $"Fathom.{kind}.{path}";
}
