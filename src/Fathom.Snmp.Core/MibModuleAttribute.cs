// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
namespace Fathom;

/// <summary>
/// <b>One information module, as C# types.</b> Declare <c>[MibModule("IF-MIB")] public static partial class IfMib;</c>
/// and the build fills it with the whole module: a <see cref="MibScalar{T}"/> per scalar, a <see cref="MibTable{TRow}"/>
/// per conceptual table with a row <c>record</c> beneath it and a <see cref="MibColumn{TRow, T}"/> per column, a
/// <see cref="MibGroup{TGroup}"/> per group of scalars with its own record, and an <c>enum</c> per enumerated
/// INTEGER — textual conventions resolved to the BCL type each one means. The module comes from the corpus
/// the SDK ships or from a <c>.mib</c> file of the project.
/// </summary>
/// <remarks>
/// A <c>.mib</c> file in the project needs none of this: its module is <c>Fathom.Mibs.AcmeFanMib</c> already. Declare a
/// class to choose its name or namespace, or for a module only the shipped corpus has.
/// The module is the unit, because it is the unit SMI defines (RFC 2578 §3) and the unit a device reports
/// implementing (<c>sysORTable</c>, RFC 3418 §2). What a device says it implements is what you can compile
/// against.
/// </remarks>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class MibModuleAttribute(string module) : Attribute
{
    /// <summary>The module that fills the declaring class, e.g. <c>IF-MIB</c>.</summary>
    public string Module { get; } = module;
}
