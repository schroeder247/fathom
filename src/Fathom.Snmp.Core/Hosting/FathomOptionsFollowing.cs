// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;

namespace Fathom;

/// <summary>
/// <b>Options made from the configuration change when it does.</b> The framework's options re-read their
/// <see cref="IConfigureOptions{TOptions}"/> only when a change token says so, and <see cref="FathomLoggingFilters"/> and
/// <see cref="FathomLoggingBuffers"/> are configured from <see cref="FathomConfiguration"/>, not from a section of their
/// own; so this is their change token source, fired after the configuration's monitor has the new value — a
/// <c>Logging</c> word written into a running context is in force at the next record, not at the next host.
/// </summary>
/// <remarks>
/// Fired from <see cref="IOptionsMonitor{TOptions}.OnChange"/> rather than sharing the configuration's own token, so
/// the rules are re-made from the value the monitor already holds, never from the one it is about to replace.
/// </remarks>
internal sealed class FathomOptionsFollowing<TOptions> : IOptionsChangeTokenSource<TOptions>, IDisposable
{
    private readonly IDisposable? _following;
    private ConfigurationReloadToken _token = new();

    public FathomOptionsFollowing(IOptionsMonitor<FathomConfiguration> configuration)
        => _following = configuration.OnChange(_ => Interlocked.Exchange(ref _token, new ConfigurationReloadToken()).OnReload());

    /// <inheritdoc/>
    public string Name => Options.DefaultName;

    /// <inheritdoc/>
    public IChangeToken GetChangeToken() => Volatile.Read(ref _token);

    /// <inheritdoc/>
    public void Dispose() => _following?.Dispose();
}
