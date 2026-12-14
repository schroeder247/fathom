// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Fathom;

/// <summary>
/// <b>The configuration's logging blocks as the framework's own filter rules.</b> A <c>Level</c>, a kind or a
/// provider named at a node becomes a <see cref="LoggerFilterRule"/> on the categories under that node's
/// path — <c>Fathom.{Kind}.{path}</c> — and the framework applies them with its own precedence: a rule on
/// a specific provider beats one on all, and the longest category prefix wins, so a target's word beats
/// its scope's beats the environment's beats the context's, like every other word in the configuration. Nothing here is a logging
/// engine: it is a few rules added to the options the host already configures, live-reloaded with them.
/// </summary>
internal sealed class FathomLoggingFilters(IOptionsMonitor<FathomConfiguration> options) : IConfigureOptions<LoggerFilterOptions>
{
    /// <inheritdoc/>
    public void Configure(LoggerFilterOptions filters)
    {
        ArgumentNullException.ThrowIfNull(filters);
        FathomConfiguration configuration = options.CurrentValue;
        // The context's word covers every category; an environment's covers its subtree, by the path prefix.
        Add(filters, configuration.Logging, null);
        foreach ((string name, FathomEnvironmentOptions environment) in configuration.Environments) Scope(filters, environment, environment.Name ?? name);
        foreach ((string name, SnmpChannelProfileOptions profile) in configuration.Channels)
            Add(filters, profile.Logging, profile.Name ?? name, [FathomLogKind.Wire]);
    }

    private static void Scope(LoggerFilterOptions filters, IFathomScopeWords scope, string path)
    {
        Add(filters, scope.Logging, path);
        foreach ((string name, FathomScopeOptions inner) in scope.Scopes) Scope(filters, inner, $"{path}.{inner.Name ?? name}");
        foreach (SnmpTargetOptions target in scope.Targets) Target(filters, target, path);
    }

    private static void Target(LoggerFilterOptions filters, SnmpTargetOptions target, string parent)
    {
        string path = $"{parent}.{target.Name ?? target.Address}";
        Add(filters, target.Logging, path);
        // A branch has no category of its own: its word applies to the target's, which is the finest the
        // wire and the poll can be told apart at. Its rules are its own; its level is the target's.
        foreach (SnmpVariableOptions variable in target.Variables) Add(filters, variable.Logging, path);
    }

    private static void Add(LoggerFilterOptions filters, FathomLoggingOptions? logging, string? path, IReadOnlyList<string>? kinds = null)
    {
        if (logging is null) return;
        kinds ??= FathomLogKind.All;
        if (logging.Level is { } level)
            foreach (string kind in kinds) filters.Rules.Add(new LoggerFilterRule(null, FathomLogKind.Category(kind, path), level, null));
        foreach ((string kind, LogLevel kindLevel) in logging.Kinds)
            filters.Rules.Add(new LoggerFilterRule(null, FathomLogKind.Category(kind, path), kindLevel, null));
        foreach ((string provider, LogLevel providerLevel) in logging.Providers)
            foreach (string kind in kinds) filters.Rules.Add(new LoggerFilterRule(provider, FathomLogKind.Category(kind, path), providerLevel, null));
    }
}
