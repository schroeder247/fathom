// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Configuration;

namespace Fathom;

/// <summary>
/// A reference to a secret, as a configuration says it: <c>secret://store/path/to/it</c>. The path's segments are the
/// sections of a configuration key, so every provider finds it under the name it already gives that key.
/// </summary>
/// <remarks>
/// Split by hand and not with <see cref="Uri"/>, which lower-cases the store's name, folds <c>..</c> in the path and
/// escapes characters a secret's name may have; a reference is a name to look up, not an address to normalise.
/// </remarks>
/// <param name="Store">The store's name under <c>Secrets</c>.</param>
/// <param name="Path">The secret's path in it, its segments joined by <c>/</c>.</param>
internal sealed record FathomSecretReference(string Store, string Path)
{
    private const string Scheme = "secret://";

    /// <summary>The path as the configuration key a provider holds it under.</summary>
    public string Key => Path.Replace("/", ConfigurationPath.KeyDelimiter, StringComparison.Ordinal);

    /// <summary>Whether a value is a reference, well formed or not: it is never the secret itself.</summary>
    /// <param name="value">The value.</param>
    public static bool Is([NotNullWhen(true)] string? value) => value is not null && value.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase);

    /// <summary>Read a reference.</summary>
    /// <param name="value">The value, one that <see cref="Is"/> a reference.</param>
    /// <exception cref="InvalidOperationException">It names no store or no secret.</exception>
    public static FathomSecretReference Parse(string value)
    {
        string[] segments = value[Scheme.Length..].Split('/');
        return segments.Length >= 2 && !segments.Any(segment => string.IsNullOrWhiteSpace(segment) || segment.Contains(ConfigurationPath.KeyDelimiter, StringComparison.Ordinal))
            ? new FathomSecretReference(segments[0], string.Join('/', segments[1..]))
            : throw new InvalidOperationException($"'{value}' is not a secret reference; write secret://store/name, the name's parts separated by '/'");
    }

    /// <inheritdoc/>
    public override string ToString() => $"{Scheme}{Store}/{Path}";
}
