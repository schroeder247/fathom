// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0

namespace Fathom;

/// <summary>
/// <b>A scope is named by its path.</b> A key under <c>Scopes</c> may be a path, <c>east/rack-3</c>, and is then the
/// scope <c>rack-3</c> inside <c>east</c>: a deep tree is written flat, each level once, and a level a path passes
/// through need not be declared. The separator is <c>/</c>, which no configuration key, host name or dotted OID uses
/// for anything else, and which the <c>Fathom:</c> drive already spells as <c>\</c>.
/// </summary>
internal static class FathomScopePath
{
    /// <summary>The separator between a path's segments.</summary>
    public const char Separator = '/';

    /// <summary>Whether a key holds more than one segment.</summary>
    /// <param name="key">A key under <c>Scopes</c>.</param>
    public static bool IsPath(string key) => key.Contains(Separator, StringComparison.Ordinal);

    /// <summary>The first segment: the scope this key is, or is beneath.</summary>
    /// <param name="key">A key under <c>Scopes</c>.</param>
    public static string Head(string key) => key.IndexOf(Separator, StringComparison.Ordinal) is int at and >= 0 ? key[..at] : key;

    /// <summary>Everything after the first segment.</summary>
    /// <param name="key">A key holding a path.</param>
    public static string Tail(string key) => key[(key.IndexOf(Separator, StringComparison.Ordinal) + 1)..];

    /// <summary>The key's segments, for a problem to check.</summary>
    /// <param name="key">A key under <c>Scopes</c>.</param>
    public static string[] Segments(string key) => key.Split(Separator);
}
