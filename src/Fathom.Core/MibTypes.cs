// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections;
using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>The MIB modules a context knows as types</b>, by module name: <c>types["IF-MIB"].Snapshot</c> is
/// <c>IfMib.Snapshot</c>. The modules <c>Fathom.Mibs</c> ships, and the assemblies the configuration's
/// <c>Mibs:</c> section names, read once each — what a surface without generics (the shell, the CLI) asks
/// when it wants the compiled shape of a name rather than a generic <see cref="SnmpRow"/>.
/// </summary>
/// <remarks>
/// <para>
/// A dictionary keyed by the module's name, because a module is the unit SMI defines (RFC 2578 §3) and a name
/// addresses exactly one: a later assembly providing the same module replaces the earlier one's entry — that
/// is how an imported module supersedes a built-in one — never a duplicate to reconcile.
/// </para>
/// <para>
/// Tables and groups are also indexed by OID (<see cref="TryGetTable"/>, <see cref="TryGetGroup"/>), because a
/// name resolves through the context's MIB to its registration first: the OID is the identity two modules
/// cannot share, where a descriptor can be reused.
/// </para>
/// </remarks>
public sealed class MibTypes : IReadOnlyDictionary<string, MibModuleTypes>
{
    private readonly FrozenDictionary<string, MibModuleTypes> _modules;
    private readonly FrozenDictionary<Oid, MibObject> _tables;
    private readonly FrozenDictionary<Oid, MibObject> _groups;

    private MibTypes(IEnumerable<MibModuleTypes> modules)
    {
        var byName = new Dictionary<string, MibModuleTypes>(StringComparer.Ordinal);
        foreach (MibModuleTypes module in modules) byName[module.Module.Name] = module;      // a later provider of a module replaces the earlier
        _modules = byName.ToFrozenDictionary(StringComparer.Ordinal);

        var tables = new Dictionary<Oid, MibObject>();
        var groups = new Dictionary<Oid, MibObject>();
        foreach (MibModuleTypes module in byName.Values)
        {
            foreach (MibObject table in module.Tables.Values) tables[table.Oid] = table;
            foreach (MibObject group in module.Groups.Values) groups[group.Oid] = group;
        }

        _tables = tables.ToFrozenDictionary();
        _groups = groups.ToFrozenDictionary();
    }

    /// <summary>The modules <c>Fathom.Mibs</c> ships as types.</summary>
    public static MibTypes BuiltIn { get; } = new(Read(typeof(MibTypes).Assembly));

    /// <summary>These types, with every module <paramref name="assemblies"/> provide; a module they provide again replaces this one's.</summary>
    /// <param name="assemblies">Assemblies of generated module classes — each a class with a static <c>Module</c>.</param>
    public MibTypes With(IEnumerable<Assembly> assemblies)
    {
        ArgumentNullException.ThrowIfNull(assemblies);
        return new MibTypes([.. _modules.Values, .. assemblies.SelectMany(Read)]);
    }

    /// <summary>The compiled table registered at <paramref name="oid"/>: a <see cref="MibTable{TRow}"/>, or a <see cref="MibTable{TRow, TKey}"/> when its INDEX keys a dictionary.</summary>
    /// <param name="oid">The table's OID.</param>
    /// <param name="table">The handle.</param>
    public bool TryGetTable(Oid oid, [MaybeNullWhen(false)] out MibObject table) => _tables.TryGetValue(oid, out table);

    /// <summary>The compiled group of scalars registered at <paramref name="oid"/>: a <see cref="MibGroup{TGroup}"/>.</summary>
    /// <param name="oid">The group's OID.</param>
    /// <param name="group">The handle.</param>
    public bool TryGetGroup(Oid oid, [MaybeNullWhen(false)] out MibObject group) => _groups.TryGetValue(oid, out group);

    /// <inheritdoc/>
    public MibModuleTypes this[string key] => _modules[key];

    /// <inheritdoc/>
    public IEnumerable<string> Keys => _modules.Keys;

    /// <inheritdoc/>
    public IEnumerable<MibModuleTypes> Values => _modules.Values;

    /// <inheritdoc/>
    public int Count => _modules.Count;

    /// <inheritdoc/>
    public bool ContainsKey(string key) => _modules.ContainsKey(key);

    /// <inheritdoc/>
    public bool TryGetValue(string key, [MaybeNullWhen(false)] out MibModuleTypes value) => _modules.TryGetValue(key, out value);

    /// <inheritdoc/>
    public IEnumerator<KeyValuePair<string, MibModuleTypes>> GetEnumerator() => ((IEnumerable<KeyValuePair<string, MibModuleTypes>>)_modules).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    // A generated module class is the one shape the emitter writes: a static class whose static Module is the
    // MibModuleReference, its handles as static properties, and a nested Snapshot.
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Generated module classes are read by their public static properties, which the emitter always writes and a trimmed host keeps by rooting the assembly it loads.")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "As above: the reflected members are the generated public statics.")]
    private static IEnumerable<MibModuleTypes> Read(Assembly assembly)
    {
        foreach (Type type in assembly.GetExportedTypes())
        {
            if (!type.IsClass || !type.IsAbstract || !type.IsSealed) continue;                // static classes only
            if (type.GetProperty("Module", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) is not MibModuleReference module) continue;

            var tables = new Dictionary<string, MibObject>(StringComparer.Ordinal);
            var groups = new Dictionary<string, MibObject>(StringComparer.Ordinal);
            foreach (PropertyInfo property in type.GetProperties(BindingFlags.Public | BindingFlags.Static))
            {
                if (!property.PropertyType.IsGenericType) continue;
                Type handle = property.PropertyType.GetGenericTypeDefinition();
                if (handle == typeof(MibTable<>) || handle == typeof(MibTable<,>)) tables[((MibObject)property.GetValue(null)!).Name] = (MibObject)property.GetValue(null)!;
                else if (handle == typeof(MibGroup<>)) groups[((MibObject)property.GetValue(null)!).Name] = (MibObject)property.GetValue(null)!;
            }

            yield return new MibModuleTypes(module, type, type.GetNestedType("Snapshot", BindingFlags.Public), tables.ToFrozenDictionary(StringComparer.Ordinal), groups.ToFrozenDictionary(StringComparer.Ordinal));
        }
    }
}

/// <summary>One module, as the types the build (or a run-time compile) made of it.</summary>
/// <param name="Module">The module.</param>
/// <param name="Class">The generated class: <c>IfMib</c>.</param>
/// <param name="Snapshot">Its <c>Snapshot</c> record — what <c>SnapshotAsync&lt;TSnapshot&gt;</c> fills — when it has one.</param>
/// <param name="Tables">Its table handles, by descriptor.</param>
/// <param name="Groups">Its group handles, by descriptor.</param>
public sealed record MibModuleTypes(MibModuleReference Module, Type Class, Type? Snapshot, IReadOnlyDictionary<string, MibObject> Tables, IReadOnlyDictionary<string, MibObject> Groups);
