// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>The section verbs are Fathom's sections' own.</b> <c>Add(name)</c> and <c>Add(name, configure)</c> extend
/// <see cref="IDictionary{TKey, TValue}"/>, and were on every string-keyed dictionary of a program that said
/// <c>using Fathom;</c>. <see cref="IFathomNamedOptions"/> keeps them to the graph's named rows, and this keeps every
/// named row in reach of them.
/// </summary>
public sealed class SectionVerbTests
{
    [Fact]
    public void Every_named_section_takes_the_verbs()
    {
        Type[] rows =
        [
            .. typeof(FathomConfiguration).Assembly.GetExportedTypes()
                .Where(type => type == typeof(FathomConfiguration) || type.Name.EndsWith("Options", StringComparison.Ordinal))
                .SelectMany(type => type.GetProperties())
                .Select(property => property.PropertyType)
                .Where(type => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IDictionary<,>)
                    && type.GetGenericArguments()[0] == typeof(string) && type.GetGenericArguments()[1] is { IsClass: true } row && row != typeof(string))
                .Select(type => type.GetGenericArguments()[1])
                .Distinct(),
        ];

        Assert.Equal(8, rows.Length);                                    // environments, scopes, watches, policies, sinks, channels, receivers, agents
        Assert.All(rows, row => Assert.True(typeof(IFathomNamedOptions).IsAssignableFrom(row), $"{row.Name} is a named section's row"));
    }

    [Fact]
    public void Only_a_named_section_takes_them()
        => Assert.All(
            typeof(FathomConfigurationExtensions).GetMethods().Where(method => method.Name == "Add" && method.IsGenericMethodDefinition),
            add => Assert.Contains(typeof(IFathomNamedOptions), add.GetGenericArguments()[0].GetGenericParameterConstraints()));
}
