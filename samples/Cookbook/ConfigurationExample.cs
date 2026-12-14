// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
namespace Fathom.Samples.Cookbook;

/// <summary>
/// Marks the function whose region a recipe shows beside its YAML: it takes nothing and returns what the region built —
/// the configuration, or the container that holds it — so ConfigurationPairTests can hold the two faces to one graph.
/// The test finds it by name, as it finds the Snippets program's own.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class ConfigurationExampleAttribute(string name) : Attribute
{
    /// <summary>The name the region and the page's <c>configuration:</c> marker share.</summary>
    public string Name { get; } = name;
}
