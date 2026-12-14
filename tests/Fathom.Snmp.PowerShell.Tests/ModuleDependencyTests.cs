// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Reflection;
using Xunit;

namespace Fathom.PowerShell.Tests;

/// <summary>
/// <b>An import that would fail later fails now, saying why.</b> A session holds one version of each assembly, so an
/// older copy another module loaded first (the Az modules ship their own Microsoft.Extensions) made Fathom's first
/// cmdlet throw a <see cref="FileLoadException"/> that named neither the module nor the fix.
/// </summary>
public sealed class ModuleDependencyTests
{
    private static readonly string Folder = Path.Combine(Path.GetTempPath(), "fathom-module");
    private static readonly Dictionary<string, Version> Needed = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Microsoft.Extensions.Logging.Abstractions"] = new Version(10, 0, 0, 0),
    };

    [Fact]
    public void An_older_copy_another_module_loaded_is_named_with_where_it_came_from()
    {
        string elsewhere = Path.Combine(Path.GetTempPath(), "az", "Microsoft.Extensions.Logging.Abstractions.dll");
        (AssemblyName, string?)[] loaded =
        [
            (new AssemblyName("Microsoft.Extensions.Logging.Abstractions, Version=8.0.0.0"), elsewhere),
            (new AssemblyName("Unrelated, Version=1.0.0.0"), elsewhere),
        ];

        string conflict = Assert.Single(ModuleDependencies.Conflicts(loaded, Needed, Folder));

        Assert.Contains("Microsoft.Extensions.Logging.Abstractions 10.0.0.0 is needed, and 8.0.0.0 is already loaded", conflict, StringComparison.Ordinal);
        Assert.Contains(elsewhere, conflict, StringComparison.Ordinal);
    }

    [Fact]
    public void A_copy_at_the_version_needed_or_later_or_the_modules_own_is_no_conflict()
        => Assert.Empty(ModuleDependencies.Conflicts(
            [
                (new AssemblyName("Microsoft.Extensions.Logging.Abstractions, Version=10.0.0.0"), Path.Combine(Path.GetTempPath(), "az", "a.dll")),
                (new AssemblyName("Microsoft.Extensions.Logging.Abstractions, Version=8.0.0.0"), Path.Combine(Folder, "Microsoft.Extensions.Logging.Abstractions.dll")),
            ],
            Needed, Folder));
}
