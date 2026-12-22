// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0

namespace Fathom;

/// <summary>Where MIB modules come from.</summary>
[OptionsSection("mibs", FathomOptionsCardinality.One, Order = 20)]
public sealed class SnmpMibOptions
{
    /// <summary>Directories of <c>.mib</c> files to import at startup.</summary>
    public IList<string> Directories { get; } = [];

    /// <summary>Individual module files to import.</summary>
    public IList<string> Modules { get; } = [];

    /// <summary>
    /// Compiled MIB assemblies to load as types, by path — a cache entry's directory, or the assembly in it. Only
    /// what Fathom compiled on this machine, as this user or for all users, is ever loaded: every one must verify
    /// under this user's or this machine's signing key, and the MIB text it was compiled from must still be here,
    /// unchanged. An assembly compiled anywhere else is refused; name its <c>.mib</c> file in <see cref="Modules"/>
    /// and it is compiled here. <c>Import-SnmpMib</c> writes the assembly it compiled here.
    /// </summary>
    public IList<string> Assemblies { get; } = [];

    /// <summary>
    /// Whether a host with a MIB compiler (the PowerShell module, the CLI, or <c>AddSnmpMibCompiler()</c>) compiles
    /// the MIB text <see cref="Modules"/> and <see cref="Directories"/> name into the user's cache at start, when an
    /// entry is missing or stale, so the modules are types as well as names. On by default; a host without a
    /// compiler loads what is already compiled and current.
    /// </summary>
    public bool Compile { get; set; } = true;

    /// <summary>
    /// Whether the corpus follows its directories and files: a module written, changed or removed re-imports
    /// the corpus and re-composes the tree over the new names. On by default.
    /// </summary>
    public bool Follow { get; set; } = true;

    /// <summary>How long the files must be quiet before a change is taken, so a burst of writes imports once.</summary>
    public TimeSpan Settle { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Whether net-snmp's MIB directories are searched too, as <c>snmpwalk</c> searches them: <c>MIBDIRS</c> when it is
    /// set (a leading <c>+</c> adds to the defaults), else <c>~/.snmp/mibs</c>, <c>/usr/local/share/snmp/mibs</c> and
    /// <c>/usr/share/snmp/mibs</c> -- those that exist. Off by default. Their MIB text is read as names and, with a
    /// compiler, compiled by Fathom into its own signed cache; nothing in them is ever loaded as code.
    /// </summary>
    public bool NetSnmpDirectories { get; set; }

    /// <summary>The directories the corpus is read from: <see cref="Directories"/>, then net-snmp's when <see cref="NetSnmpDirectories"/> is on.</summary>
    public IReadOnlyList<string> Searched()
        => NetSnmpDirectories ? [.. Directories, .. MibDirectoryLoader.NetSnmpDirectories().Where(found => !Directories.Contains(found, StringComparer.Ordinal))] : [.. Directories];

    /// <summary>
    /// Modules handed over as text in code. Internal because a payload only code can supply is not a
    /// configuration key — but it is still recorded on the graph, so one composition root builds the corpus
    /// however it was declared (CONVENTIONS §2a).
    /// </summary>
    internal List<SnmpInlineModule> Inline { get; } = [];

    /// <summary>Shaping handed over in code, which a configuration cannot carry.</summary>
    internal List<Func<SnmpMib, SnmpMib>> Configure { get; } = [];
}

/// <summary>
/// A module handed over as text in code. A named type rather than a tuple: the configuration binding
/// generator emits code it cannot compile for a tuple-typed member, even an internal one.
/// </summary>
/// <param name="Name">What to call it if the text does not name itself.</param>
/// <param name="Text">The module's contents.</param>
internal sealed record SnmpInlineModule(string Name, string Text);
