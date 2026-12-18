// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
namespace Fathom.Core.Tests;

/// <summary>
/// A policy is in force only where a level assigns it. Tests about what a policy <i>does</i> assign the ones they
/// left unassigned at every environment, in name order and ahead of what was assigned there — what an operator
/// writes for a policy meant for the whole estate.
/// </summary>
internal static class Assigned
{
    public static FathomConfiguration Everywhere(this FathomConfiguration configuration)
    {
        var named = new HashSet<string>(StringComparer.Ordinal);
        foreach (FathomEnvironmentOptions environment in configuration.Environments.Values) Collect(environment, named);
        string[] unassigned = [.. configuration.Policies.Keys.Where(name => !named.Contains(name)).Order(StringComparer.Ordinal)];
        foreach (FathomEnvironmentOptions environment in configuration.Environments.Values)
            for (int i = unassigned.Length - 1; i >= 0; i--) environment.Policies.Insert(0, unassigned[i]);
        return configuration;
    }

    private static void Collect(IFathomScopeWords level, HashSet<string> named)
    {
        named.UnionWith(level.Policies);
        foreach (SnmpVariableOptions variable in level.Variables) named.UnionWith(variable.Policies);
        foreach (SnmpTargetOptions target in level.Targets.Values)
        {
            named.UnionWith(target.Policies);
            foreach (SnmpVariableOptions variable in target.Variables) named.UnionWith(variable.Policies);
        }

        foreach (FathomScopeOptions scope in level.Scopes.Values) Collect(scope, named);
    }
}
