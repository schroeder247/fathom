// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.Diagnostics.Buffering;
using Microsoft.Extensions.Options;

namespace Fathom;

/// <summary>
/// <b>The configuration's <c>Buffer</c> words become the host's buffering rules.</b> <c>Logging: { Buffer: Debug }</c>
/// under a node holds everything that node's kinds log at Debug and below in the host's global log buffer
/// instead of emitting it, and a poll failing beneath flushes the buffer — so the wire trace that led to a
/// failure is emitted, and the wire trace of a tick that went fine never is. The rules are written here, on
/// the framework's <see cref="GlobalLogBufferingOptions"/>, the way <see cref="FathomLoggingFilters"/> writes
/// the configuration's levels on the host's filter options; the buffer itself is the host's to add
/// (<c>builder.Logging.AddGlobalBuffer(...)</c>), and without one the words rest.
/// </summary>
internal sealed class FathomLoggingBuffers(IOptionsMonitor<FathomConfiguration> options) : IConfigureOptions<GlobalLogBufferingOptions>
{
    /// <inheritdoc/>
    public void Configure(GlobalLogBufferingOptions buffering)
    {
        ArgumentNullException.ThrowIfNull(buffering);
        FathomConfiguration configuration = options.CurrentValue;
        Add(buffering, configuration.Logging, null);
        foreach ((string name, FathomEnvironmentOptions environment) in configuration.Environments) Scope(buffering, environment, environment.Name ?? name);
        foreach ((string name, SnmpChannelProfileOptions profile) in configuration.Channels)
            Add(buffering, profile.Logging, profile.Name ?? name, [FathomLogKind.Wire]);
    }

    private static void Scope(GlobalLogBufferingOptions buffering, IFathomScopeWords scope, string path)
    {
        Add(buffering, scope.Logging, path);
        foreach ((string name, FathomScopeOptions inner) in scope.Scopes) Scope(buffering, inner, $"{path}.{inner.Name ?? name}");
        foreach (SnmpTargetOptions target in scope.Targets) Add(buffering, target.Logging, $"{path}.{target.Name ?? target.Address}");
    }

    private static void Add(GlobalLogBufferingOptions buffering, FathomLoggingOptions? logging, string? path, IReadOnlyList<string>? kinds = null)
    {
        if (logging?.Buffer is not { } level) return;
        foreach (string kind in kinds ?? FathomLogKind.All)
            buffering.Rules.Add(new LogBufferingFilterRule(categoryName: FathomLogKind.Category(kind, path), logLevel: level));
    }
}
