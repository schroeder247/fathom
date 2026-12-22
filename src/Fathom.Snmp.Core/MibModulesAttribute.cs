// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
namespace Fathom;

/// <summary>
/// <b>Where the project's MIB modules go, and which.</b> Every module in the project's <c>.mib</c> files is a class
/// without being asked for — <c>ACME-FAN-MIB</c> is <c>Fathom.Mibs.AcmeFanMib</c> — with its handles, its rows and their
/// typed keys, its client and its <c>Snapshot</c>. <c>[assembly: MibModules(Namespace = "Acme.Mibs")]</c> puts them in a
/// namespace of your own, and <see cref="Include"/> compiles some of them.
/// </summary>
/// <remarks>
/// A module a class already declares with <see cref="MibModuleAttribute"/> is that class's, and is not emitted twice; nor
/// is one the namespace already holds from a reference, as <c>Fathom.Mibs</c> holds <c>IfMib</c>.
/// </remarks>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = false, Inherited = false)]
public sealed class MibModulesAttribute : Attribute
{
    /// <summary>The namespace the compiled modules are emitted in; <c>Fathom.Mibs</c>, beside the standard modules, when not given.</summary>
    public string? Namespace { get; init; }

    /// <summary>
    /// The modules to compile, by name, comma-separated, <c>*</c> matching any run of characters: <c>"CISCO-*"</c>, <c>"IF-MIB"</c>.
    /// Every module the files hold when not given. The other files are still read, so what a compiled module
    /// imports from them is placed; they are only not emitted as classes.
    /// </summary>
    /// <remarks>
    /// The whole public corpus does not fit one assembly: its descriptors alone exceed the 16 MB string heap
    /// ECMA-335 allows (II.24.2.4), so a corpus that size is compiled as several assemblies, each including its part.
    /// </remarks>
    public string? Include { get; init; }
}
