// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Reflection;
using Xunit;

namespace Fathom.PowerShell.Tests;

/// <summary>The module's surface as other code meets it: what it may build on, and what it may not.</summary>
public sealed class SurfaceTests
{
    /// <summary>
    /// <b>The cmdlet bases are the module's own.</b> A cmdlet's base class must be public, because the cmdlet is; but a
    /// base open to other assemblies is an extension point nobody designed, whose insides another module's cmdlets would
    /// then depend on. Each base's constructors are <c>private protected</c>, so only this assembly derives from it.
    /// </summary>
    [Fact]
    public void Every_cmdlet_base_is_closed_to_other_assemblies()
    {
        List<string> open = [.. typeof(GetSnmpValueCommand).Assembly.GetExportedTypes()
            .Where(type => type is { IsAbstract: true, IsSealed: false, IsInterface: false })
            .Where(type => type.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .Any(constructor => constructor.IsPublic || constructor.IsFamily || constructor.IsFamilyOrAssembly))
            .Select(type => type.FullName!)];

        Assert.True(open.Count == 0, "give each a private protected constructor:\n  " + string.Join("\n  ", open));
    }
}
