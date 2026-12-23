// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.Configuration;

namespace Fathom;

/// <summary>
/// <b>A provider that knows what is beneath a key without reading every key.</b> The framework's
/// <see cref="ConfigurationProvider.GetChildKeys"/> scans the whole flat map for each section it is asked about, and a
/// binder asks about every section: five thousand targets took seconds to bind, several times for each change (beta
/// PSB-005). The keys are indexed by their section once for each map the provider holds, on the first question.
/// </summary>
internal abstract class FathomIndexedProvider : ConfigurationProvider
{
    private Index? _index;

    /// <inheritdoc/>
    public override void Set(string key, string? value)
    {
        base.Set(key, value);
        _index = null;
    }

    /// <inheritdoc/>
    public override IEnumerable<string> GetChildKeys(IEnumerable<string> earlierKeys, string? parentPath)
    {
        IDictionary<string, string?> data = Data;
        Index index = _index is { } made && ReferenceEquals(made.Of, data) ? made : _index = new Index(data);
        List<string> keys = [.. index.Beneath(parentPath), .. earlierKeys];
        keys.Sort(ConfigurationKeyComparer.Instance);
        return keys;
    }

    // The keys directly beneath each section of one map; the map is replaced whole when the configuration changes.
    private sealed class Index
    {
        private readonly HashSet<string> _root = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, HashSet<string>> _sections = new(StringComparer.OrdinalIgnoreCase);

        public Index(IDictionary<string, string?> data)
        {
            Of = data;
            foreach (string path in data.Keys)
            {
                HashSet<string> beneath = _root;
                for (int start = 0, end; ; start = end + 1)
                {
                    end = path.IndexOf(ConfigurationPath.KeyDelimiter, start, StringComparison.Ordinal);
                    beneath.Add(end < 0 ? path[start..] : path[start..end]);
                    if (end < 0) break;
                    string section = path[..end];
                    if (!_sections.TryGetValue(section, out beneath!)) _sections[section] = beneath = new(StringComparer.OrdinalIgnoreCase);
                }
            }
        }

        public IDictionary<string, string?> Of { get; }

        public HashSet<string> Beneath(string? section)
            => section is null ? _root : _sections.TryGetValue(section, out HashSet<string>? keys) ? keys : [];
    }
}
