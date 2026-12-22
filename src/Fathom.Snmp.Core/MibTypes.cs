// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections;
using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.Loader;
using Microsoft.Extensions.Logging;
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
public sealed class MibTypes : IReadOnlyDictionary<string, MibModuleTypes>, IDisposable
{
    private readonly IReadOnlyList<AssemblyLoadContext> _contexts;
    private readonly FrozenDictionary<string, MibModuleTypes> _modules;
    private readonly FrozenDictionary<Oid, MibObject> _tables;
    private readonly FrozenDictionary<Oid, MibObject> _groups;

    private MibTypes(IEnumerable<MibModuleTypes> modules, IReadOnlyList<AssemblyLoadContext>? contexts = null)
    {
        _contexts = contexts ?? [];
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
        return new MibTypes([.. _modules.Values, .. assemblies.SelectMany(Read)], _contexts);
    }

    /// <summary>
    /// <b>The types a configuration's <c>Mibs:</c> section makes</b>: the built-in modules, then for every MIB source
    /// file it names the assembly compiled from it — the machine's cache, then the user's, so the user's replaces the
    /// machine's, which replaces the SDK's. Each is checked
    /// (<see cref="MibAssemblyStore.Check(string, IEnumerable{System.Security.Cryptography.ECDsa}, out MibAssemblyManifest, out byte[], out string)"/>, under the scopes' keys) and loaded from the bytes that checked into its own collectible
    /// <see cref="MibAssemblyLoadContext"/>; a missing or stale user entry is compiled first when a
    /// <paramref name="compiler"/> is given and the section says <c>Compile</c>. Nothing here throws for a MIB: an
    /// assembly that will not load is logged and left out, and its module stays names only.
    /// </summary>
    /// <param name="mibs">The section.</param>
    /// <param name="compiler">A compiler, when the host registered one.</param>
    /// <param name="logger">Where each load, refusal and compile is said.</param>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "A compiled MIB assembly is a plugin: code the host did not reference. A trimmed host cannot load one, and the SDK documents that MIB assemblies need an untrimmed host.")]
    public static MibTypes Compose(SnmpMibOptions? mibs, IMibAssemblyCompiler? compiler = null, ILogger? logger = null)
        => mibs is null || (mibs.Modules.Count == 0 && mibs.Searched().Count == 0) ? BuiltIn : Compose(mibs, [], compiler, logger);

    /// <summary>
    /// <b>The types of cache entries named by path</b>: the built-in modules, then each entry's — a cache entry's
    /// directory, or the assembly in it. For a tool that looks after the caches and lists what they hold; a
    /// configuration names MIB text, never an assembly. Each entry is checked exactly as <see cref="Compose(SnmpMibOptions?, IMibAssemblyCompiler?, ILogger?)"/>
    /// checks one: it loads only when Fathom compiled it here, as this user or for this machine, and its MIB text is unchanged.
    /// </summary>
    /// <param name="entries">The entries.</param>
    /// <param name="logger">Where each load and refusal is said.</param>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "As Compose: a compiled MIB assembly is a plugin, and a trimmed host cannot load one.")]
    public static MibTypes FromEntries(IEnumerable<string> entries, ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(entries);
        return Compose(new SnmpMibOptions(), [.. entries], compiler: null, logger);
    }

    [RequiresUnreferencedCode("A compiled MIB assembly is a plugin: code the host did not reference.")]
    private static MibTypes Compose(SnmpMibOptions mibs, string[] entries, IMibAssemblyCompiler? compiler, ILogger? logger)
    {
        logger ??= Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

        var contexts = new List<AssemblyLoadContext>();
        var modules = new Dictionary<string, (MibModuleTypes Types, string From)>(StringComparer.Ordinal);
        foreach (MibModuleTypes builtIn in BuiltIn.Values) modules[builtIn.Module.Name] = (builtIn, "Fathom.Snmp.Core");
        var seen = new HashSet<string>(StringComparer.Ordinal);                         // an entry named twice loads once

        void Load(string entry, byte[] bytes, MibAssemblyManifest manifest, string scope)
        {
            if (!seen.Add(Path.GetFullPath(entry))) return;

            // Asked of the bytes about to be loaded, whoever signed them: the compiler's audit ran when the assembly
            // was built, and a signature says who signed it, not what it holds.
            if (MibAssemblyRules.Refusal(bytes) is { } reaches)
            {
                logger.Refused(entry, $"{reaches}, which no MIB's types need");
                return;
            }

            string path = Path.Combine(Directory.Exists(entry) ? entry : Path.GetDirectoryName(entry)!, Path.GetFileName(manifest.Assembly));
            var context = new MibAssemblyLoadContext(path);
            contexts.Add(context);
            using var image = new MemoryStream(bytes, writable: false);
            Assembly assembly = context.LoadFromStream(image);
            foreach (MibModuleTypes module in Read(assembly))
            {
                if (modules.TryGetValue(module.Module.Name, out var replaced) && logger.IsEnabled(LogLevel.Information)) logger.Superseded(module.Module.Name, manifest.Assembly, replaced.From);
                modules[module.Module.Name] = (module, manifest.Assembly);
            }

            if (logger.IsEnabled(LogLevel.Information)) logger.Loaded(manifest.Assembly, scope, string.Join(", ", manifest.Modules));
        }

        string[] sources = [.. mibs.Modules.Where(File.Exists), .. mibs.Searched().SelectMany(directory => System.IO.Directory.Exists(MibDirectoryLoader.Split(directory).Root) ? MibDirectoryLoader.Files(directory) : [])];
        foreach (MibAssemblyScope scope in (MibAssemblyScope[])[MibAssemblyScope.AllUsers, MibAssemblyScope.CurrentUser])
        {
            // A key another user could have written signs nothing here: every entry is refused, and this is why.
            string? distrusted = MibAssemblyStore.Distrusted(scope);
            foreach (string source in sources)
            {
                string entry = MibAssemblyStore.Entry(scope, source);
                MibAssemblyState state = MibAssemblyStore.Check(entry, MibAssemblyStore.PublicKeys(scope), out MibAssemblyManifest? manifest, out byte[]? bytes, out string reason);
                if (state is MibAssemblyState.Refused && distrusted is not null) reason = distrusted;
                if (state is not MibAssemblyState.Current && scope is MibAssemblyScope.CurrentUser && compiler is not null && mibs.Compile)
                {
                    if (state is MibAssemblyState.Stale && logger.IsEnabled(LogLevel.Information)) logger.Stale(source, scope.ToString(), reason);
                    if (state is MibAssemblyState.Refused) logger.Refused(entry, reason);
                    try
                    {
                        MibAssemblyManifest compiled = compiler.Compile(source, scope, search: sources);
                        if (compiled.Modules.Count == 0) continue;                                // conventions only: read by what imports it
                        if (logger.IsEnabled(LogLevel.Information)) logger.Compiled(source, scope.ToString(), string.Join(", ", compiled.Modules));
                        state = MibAssemblyStore.Check(entry, MibAssemblyStore.PublicKeys(scope), out manifest, out bytes, out reason);
                    }
                    catch (MibCompileException failed)
                    {
                        logger.CompileFailed(source, failed.Message);
                        continue;
                    }
                }

                if (state is MibAssemblyState.Current) Load(entry, bytes!, manifest!, scope.ToString());
                else if (state is MibAssemblyState.Refused) logger.Refused(entry, reason);
                else if (state is MibAssemblyState.Stale && logger.IsEnabled(LogLevel.Information)) logger.Stale(source, scope.ToString(), reason);
            }
        }

        // Entries named by path: verified under either scope's key, never trusted for being named.
        foreach (string named in entries)
        {
            MibAssemblyState state = MibAssemblyStore.Check(named, [.. MibAssemblyStore.PublicKeys(MibAssemblyScope.AllUsers), .. MibAssemblyStore.PublicKeys(MibAssemblyScope.CurrentUser)], out MibAssemblyManifest? manifest, out byte[]? bytes, out string reason);
            if (state is MibAssemblyState.Current) Load(File.Exists(named) ? Path.GetDirectoryName(Path.GetFullPath(named))! : named, bytes!, manifest!, "configured");
            else if (!seen.Contains(Path.GetFullPath(File.Exists(named) ? Path.GetDirectoryName(Path.GetFullPath(named))! : named))) logger.Refused(named, reason);
        }

        return new MibTypes(modules.Values.Select(value => value.Types), contexts);
    }

    /// <summary>Unload the compiled assemblies these types were read from; the built-in ones stay, as they are the SDK's.</summary>
    public void Dispose()
    {
        // Once: a container that resolved this set more than once disposes it more than once, and an unloading
        // context must not be asked to unload again.
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        foreach (AssemblyLoadContext context in _contexts) context.Unload();
    }

    private int _disposed;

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
    [UnconditionalSuppressMessage("Trimming", "IL2065", Justification = "As above: the types are an assembly's exported module classes, read by name; under native AOT no module assembly can be loaded at run time, so this only ever reads the ones compiled in.")]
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
