// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
namespace Fathom;

/// <summary>
/// <b>Declare a record to be filled with a conceptual table's columns.</b> Put it on a <c>partial</c>
/// record, name the table, list the <c>.mib</c> file as an <c>AdditionalFiles</c> item, and the build gives
/// it one typed property per column plus the binding a table read needs.
/// </summary>
/// <remarks>
/// <para>
/// <c>[MibTable("ifTable")] public partial record Interface;</c>
/// </para>
/// <para>
/// <b>You name it, so you can name it well.</b> The generator used to invent
/// <c>Fathom.Mibs.IfRow</c> out of nowhere: a public type in a namespace nobody chose, that no source file
/// mentioned, whose name and accessibility were not yours. The general philosophy calls that out by name —
/// a generator fills hooks the author declared, and "generated new members the author did not declare" is
/// the anti-pattern. Now the record is yours and the columns are derived.
/// </para>
/// <para>
/// <b>Columns are named, not positional.</b> The old record took its columns as constructor parameters in
/// the MIB's arc order, so adding a column to the module silently changed what every positional call site
/// meant. Properties have no order to get wrong, and a column a device did not report simply keeps its
/// type's default — a sparse row is normal, and a table that threw on the first absent column would be
/// unusable against real devices.
/// </para>
/// </remarks>
/// <param name="table">The conceptual table's descriptor, as its module spells it (<c>ifTable</c>).</param>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, AllowMultiple = false, Inherited = false)]
public sealed class MibTableAttribute(string table) : Attribute
{
    /// <summary>The table whose columns fill the declaring record.</summary>
    public string Table { get; } = table;
}
