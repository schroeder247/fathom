// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
namespace Snippets;

/// <summary>
/// The method that builds one of a page's configurations in code. The page shows that code and the same configuration
/// as YAML, side by side, and <c>ConfigurationPairTests</c> binds the page's YAML of this name with the product's own
/// YAML reader and holds the two to one configuration (docs/DOCS-PLAN.md §3, rule 10). It sits outside the region, so a
/// reader sees the configuration, never this.
/// </summary>
/// <param name="name">The pair's name: the region the C# tab shows and the YAML fence's <c>configuration:</c> marker.</param>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class ConfigurationExampleAttribute(string name) : Attribute
{
    /// <summary>The pair's name.</summary>
    public string Name { get; } = name;
}
