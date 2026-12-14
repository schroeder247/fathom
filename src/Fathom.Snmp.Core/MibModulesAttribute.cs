// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
namespace Fathom;

/// <summary>
/// <b>Compile every MIB module the project gives the compiler.</b> With
/// <c>[assembly: MibModules(Namespace = "Acme.Mibs")]</c> and the files as <c>&lt;AdditionalFiles Include="mibs/**/*.mib" /&gt;</c>,
/// each module in them becomes a class — <c>ACME-MIB</c> is <c>Acme.Mibs.AcmeMib</c> — with its handles, its rows
/// and their typed keys, and its <c>Snapshot</c>, exactly as <c>[MibModule("ACME-MIB")]</c> on a class of your own
/// would give it.
/// </summary>
/// <remarks>
/// One declaration for the directory rather than one per module: the generator still emits nothing nobody
/// asked for, and dropping a vendor's MIB into the folder is all a new module takes. A module a class already
/// declares with <see cref="MibModuleAttribute"/> is that class's, and is not emitted twice.
/// </remarks>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = false, Inherited = false)]
public sealed class MibModulesAttribute : Attribute
{
    /// <summary>The namespace the compiled modules are emitted in; the assembly's root namespace when not given.</summary>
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
