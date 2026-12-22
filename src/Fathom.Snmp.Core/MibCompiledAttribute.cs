// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;

namespace Fathom;

/// <summary>
/// <b>This assembly compiled a MIB module into <paramref name="module"/>.</b> The generator writes it, and reads it from the
/// assemblies a project references, so <c>Fathom.Mibs.CompiledMibs.All</c> is every module a program was built with.
/// </summary>
/// <param name="module">The module's class: <c>typeof(AcmeFanMib)</c>.</param>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true, Inherited = false)]
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class MibCompiledAttribute(Type module) : Attribute
{
    /// <summary>The module's class.</summary>
    public Type Module { get; } = module;
}
