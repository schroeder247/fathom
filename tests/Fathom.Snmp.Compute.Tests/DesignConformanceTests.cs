// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Reflection;
using Xunit;

namespace Fathom.Compute.Tests;

/// <summary>
/// <b>The server's assemblies keep the rules the SDK's do.</b> <c>Fathom.Snmp.Core</c>'s conformance facts read its three
/// layers only, so each server assembly states the rules that apply to it beside its own tests.
/// </summary>
public sealed class DesignConformanceTests
{
    private static readonly Assembly Compute = typeof(FathomMoments).Assembly;

    /// <summary>
    /// CONVENTIONS §6: <c>Snmp</c> names what SNMP defines; <c>Fathom</c> names the rest. Compute is Fathom's own
    /// concept -- it would mean the same over any protocol -- so every public type it declares says so.
    /// </summary>
    [Fact]
    public void Every_public_type_is_named_for_Fathom()
    {
        List<string> offenders = [.. Compute.GetExportedTypes()
            .Select(type => type.Name)
            .Where(name => !name.StartsWith("Fathom", StringComparison.Ordinal) && !name.StartsWith("IFathom", StringComparison.Ordinal))];

        Assert.True(offenders.Count == 0, "named for something other than Fathom: " + string.Join(", ", offenders));
    }

    /// <summary>An aggregate is a value: every public type that adds is a struct, so a partial is copied, never shared.</summary>
    [Fact]
    public void Every_aggregate_is_a_value()
    {
        List<string> offenders = [.. Compute.GetExportedTypes()
            .Where(type => type.GetInterfaces().Any(contract => contract.IsGenericType && contract.GetGenericTypeDefinition() == typeof(IFathomAggregate<,>)))
            .Where(type => !type.IsValueType)
            .Select(type => type.Name)];

        Assert.True(offenders.Count == 0, "an aggregate that is not a value: " + string.Join(", ", offenders));
    }
}
