// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Microsoft.Extensions.Options;

namespace Fathom;

/// <summary>
/// The USM users the configuration graph declares, as a store like any other.
/// </summary>
/// <remarks>
/// <para>
/// This is what makes credentials <b>pluggable rather than special</b>: a deployment that keeps its users in
/// a file, a directory, systemd credentials or the kernel keyring swaps the store and changes nothing else,
/// because everything downstream sees one <see cref="IUsmUserStore"/>. The graph is simply the store you get
/// when the users are declared in configuration.
/// </para>
/// <para>
/// It reads the graph on <i>every</i> call rather than caching, so a rotation in the file is live. Where
/// that costs too much, <c>WithCache</c> is the decorator for it — and the fact that it is a decorator, not
/// a flag here, is the point.
/// </para>
/// </remarks>
public sealed class SnmpGraphUsmUserStore : IUsmUserStore
{
    private readonly IOptionsMonitor<FathomConfiguration> _options;

    /// <summary>Read users from the graph.</summary>
    /// <param name="options">The graph to read.</param>
    public SnmpGraphUsmUserStore(IOptionsMonitor<FathomConfiguration> options)
        => _options = options ?? throw new ArgumentNullException(nameof(options));

    /// <inheritdoc/>
    public IReadOnlyDictionary<string, UsmUser> GetUsers()
        => FathomEnvironmentComposition.Users(_options.CurrentValue.Security);
}
