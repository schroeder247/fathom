// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections;
using System.Collections.Frozen;
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>The MIB, as the two lookups it actually is.</b> A name becomes a position on the way down; a position
/// becomes a name on the way up. Nothing else about a MIB is needed to run one.
/// </summary>
/// <remarks>
/// <para>
/// <b>It is a sorted array, not a trie.</b> The nodes are held once, ordered by OID, with a
/// <see cref="FrozenDictionary{TKey,TValue}"/> over the names. That single ordering answers every question:
/// an exact OID is a binary search, the node <i>above</i> an instance is the same search walked back to the
/// nearest prefix, and a subtree is a contiguous run. The SDK this replaces built a per-level
/// <c>Dictionary&lt;uint, TrieNode&gt;</c> to do the same work — hundreds of dictionaries, a pointer chase per
/// arc, and no ordered enumeration, all to reimplement <see cref="Array.BinarySearch{T}(T[], T)"/>.
/// </para>
/// <para>
/// <b>Resolution happens once, where the tree is built.</b> That is the whole reason names are allowed at
/// all: a caller writes <c>ifInOctets</c>, the plan carries an OID, and the polling path never sees a string.
/// </para>
/// <para>Immutable, and therefore free to share across every node of the tree and every thread polling it.</para>
/// </remarks>
[System.Runtime.CompilerServices.CollectionBuilder(typeof(SnmpMib), nameof(SnmpMib.Create))]
public sealed class SnmpMib : IReadOnlyList<MibNode>
{
    private static readonly Lazy<SnmpMib> Standard = new(
        () => new SnmpMib(MibIndex.LoadEmbedded()), LazyThreadSafetyMode.ExecutionAndPublication);

    private readonly MibNode[] _nodes;              // by OID, ascending: the tree
    private readonly Oid[] _oids;                   // the same keys, unboxed and contiguous, for the search
    private readonly FrozenDictionary<string, MibNode> _byName;

    // The same table, asked with a span. A descriptor with an instance suffix -- `ifDescr.1` -- would
    // otherwise cost two strings to resolve: one to cut the descriptor out, one to cut the index out. The
    // dictionary can answer the span itself, so it costs none.
    private readonly FrozenDictionary<string, MibNode>.AlternateLookup<ReadOnlySpan<char>> _byNameSpan;
    private readonly Lazy<FrozenDictionary<string, MibModule>> _modules;
    private readonly Lazy<FrozenDictionary<string, MibNode>> _conventions;

    /// <summary>A MIB of these nodes: what a collection expression <c>[node, node]</c> builds, as the constructor does.</summary>
    /// <param name="items">The elements, in order.</param>
    public static SnmpMib Create(ReadOnlySpan<MibNode> items) => new(items.ToArray());

    /// <summary>Build a MIB from a set of nodes.</summary>
    /// <param name="nodes">
    /// The nodes, in any order. Duplicates by OID collapse to the first given, which is what lets a vendor
    /// module be layered over the standard corpus by simple concatenation.
    /// </param>
    public SnmpMib(IEnumerable<MibNode> nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);

        _nodes = [.. nodes.DistinctBy(n => n.Oid).Order()];
        _oids = [.. _nodes.Select(n => n.Oid)];

        // Both the bare descriptor and every MODULE::descriptor it is known by. Descriptors are unique across
        // the standard corpus by RFC 2578 §3.1, but a vendor module may still collide with one, and the
        // qualified form is how the world says which it meant.
        _byName = _nodes
            .SelectMany(node => Names(node).Select(name => KeyValuePair.Create(name, node)))
            .DistinctBy(entry => entry.Key, StringComparer.Ordinal)
            .ToFrozenDictionary(StringComparer.Ordinal);
        _byNameSpan = _byName.GetAlternateLookup<ReadOnlySpan<char>>();

        _modules = new Lazy<FrozenDictionary<string, MibModule>>(() => _nodes
            .SelectMany(node => node.Module
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(module => (Module: module, Node: node)))
            .GroupBy(entry => entry.Module, StringComparer.Ordinal)
            .ToFrozenDictionary(
                group => group.Key,
                group => new MibModule(group.Key, group.Select(entry => entry.Node)),
                StringComparer.Ordinal));

        // Each textual convention an object here is typed by, as an object carries it: its base syntax, hint and
        // labels. The one that says most stands for it: an object may refine a convention to fewer labels, and two
        // modules may define a convention of one name (TOKEN-RING-RMON-MIB's MacAddress has no hint; SNMPv2-TC's does).
        _conventions = new Lazy<FrozenDictionary<string, MibNode>>(() => _nodes
            .Where(node => node.Syntax is not null && node.SyntaxName is { Length: > 0 })
            .GroupBy(node => node.SyntaxName!, StringComparer.Ordinal)
            .ToFrozenDictionary(
                group => group.Key,
                group => group.OrderByDescending(node => node.Enumeration.Count).ThenByDescending(node => node.DisplayHint is not null).First(),
                StringComparer.Ordinal));
    }

    /// <summary>
    /// An object this MIB types by the textual convention <paramref name="convention"/>, which carries what the
    /// convention reduces to; <see langword="null"/> when no object here uses it. This is how a vendor module that
    /// imports <c>TruthValue</c> from SNMPv2-TC, a module the shipped corpus holds only as its objects, has a type.
    /// </summary>
    /// <param name="convention">The convention's name.</param>
    internal MibNode? TypedBy(string convention) => _conventions.Value.GetValueOrDefault(convention);

    private static IEnumerable<string> Names(MibNode node)
    {
        string[] modules = node.Module.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (string name in node.Aliases.Prepend(node.Name))
        {
            yield return name;
            foreach (string module in modules) yield return $"{module}::{name}";
        }
    }

    /// <summary>The standard RFC corpus, parsed once on first use.</summary>
    public static SnmpMib Default => Standard.Value;

    /// <summary>
    /// The anchors every module may take for granted. RFC 1155 §5 registers them and no module restates
    /// where they are, so an import of a file that says <c>{ enterprises 9999 }</c> needs them from here.
    /// </summary>
    public static IReadOnlyList<MibNode> WellKnownRoots { get; } =
    [
        new() { Name = "iso", Oid = Oid.Parse("1"), Module = "SNMPv2-SMI" },
        new() { Name = "org", Oid = Oid.Parse("1.3"), Module = "SNMPv2-SMI" },
        new() { Name = "dod", Oid = Oid.Parse("1.3.6"), Module = "SNMPv2-SMI" },
        new() { Name = "internet", Oid = Oid.Parse("1.3.6.1"), Module = "SNMPv2-SMI" },
        new() { Name = "directory", Oid = Oid.Parse("1.3.6.1.1"), Module = "SNMPv2-SMI" },
        new() { Name = "mgmt", Oid = Oid.Parse("1.3.6.1.2"), Module = "SNMPv2-SMI" },
        new() { Name = "mib-2", Oid = Oid.Parse("1.3.6.1.2.1"), Module = "SNMPv2-SMI" },
        new() { Name = "transmission", Oid = Oid.Parse("1.3.6.1.2.1.10"), Module = "SNMPv2-SMI" },
        new() { Name = "experimental", Oid = Oid.Parse("1.3.6.1.3"), Module = "SNMPv2-SMI" },
        new() { Name = "private", Oid = Oid.Parse("1.3.6.1.4"), Module = "SNMPv2-SMI" },
        new() { Name = "enterprises", Oid = Oid.Parse("1.3.6.1.4.1"), Module = "SNMPv2-SMI" },
        new() { Name = "security", Oid = Oid.Parse("1.3.6.1.5"), Module = "SNMPv2-SMI" },
        new() { Name = "snmpV2", Oid = Oid.Parse("1.3.6.1.6"), Module = "SNMPv2-SMI" },
    ];

    /// <summary>
    /// A MIB that knows nothing. Not a null: an SDK used with dotted OIDs only must take the same path as one
    /// with the whole corpus loaded, or the untested path is the one production runs.
    /// </summary>
    public static SnmpMib Empty { get; } = new([]);

    /// <summary>How many nodes it holds.</summary>
    public int Count => _nodes.Length;

    /// <summary>The node at <paramref name="index"/> in tree order.</summary>
    /// <param name="index">The position.</param>
    public MibNode this[int index] => _nodes[index];

    /// <inheritdoc/>
    public IEnumerator<MibNode> GetEnumerator() => ((IEnumerable<MibNode>)_nodes).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>A corpus with these nodes folded in.</summary>
    /// <remarks>
    /// <para>
    /// <b>A merge, not a replacement.</b> Two sources describing one OID each know some of the truth: the
    /// embedded index carries display hints and units the RFCs settled long ago, an imported module carries
    /// the descriptor's own module name and whatever its own text says. Folding used to be
    /// <c>nodes.Concat(_nodes)</c> with first-wins de-duplication, so the newcomer shadowed the incumbent
    /// <i>whole</i> — and an importer that knew less silently replaced one that knew more. Importing the
    /// standard modules over the shipped corpus dropped 247 display hints, and a MAC address that had
    /// rendered <c>AA:BB:CC:DD:EE:FF</c> came out <c>0xAABBCCDDEEFF</c>. It fired by itself, because
    /// <c>Follow</c> is on by default.
    /// </para>
    /// <para>
    /// The rule is per field, not per node: <b>the newcomer wins where it has something to say, and is
    /// silent elsewhere.</b> An update can correct any fact and cannot erase one by not mentioning it.
    /// </para>
    /// </remarks>
    /// <param name="nodes">The nodes to fold in.</param>
    public SnmpMib With(IEnumerable<MibNode> nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);

        var folded = new Dictionary<Oid, MibNode>();
        foreach (MibNode incoming in nodes)
            folded[incoming.Oid] = folded.TryGetValue(incoming.Oid, out MibNode? seen) ? Fold(seen, incoming) : incoming;

        var merged = new List<MibNode>(_nodes.Length + folded.Count);
        foreach (MibNode existing in _nodes)
            merged.Add(folded.Remove(existing.Oid, out MibNode? incoming) ? Fold(existing, incoming) : existing);
        merged.AddRange(folded.Values);

        return new SnmpMib(merged);
    }

    /// <summary>
    /// A corpus with these compiled modules folded in: <c>mib.With(CompiledMibs.All)</c> is every module the program was
    /// built with, the list the generator writes.
    /// </summary>
    /// <param name="modules">The modules.</param>
    public SnmpMib With(IReadOnlyList<MibModuleReference> modules)
    {
        ArgumentNullException.ThrowIfNull(modules);
        return With(modules.SelectMany(static module => module));
    }

    // Field by field: what the newcomer says, or what was already known where it says nothing. Kind and
    // Access are enums with no "unset", so the newcomer's word stands -- it read the module, the index only
    // ever read a row of a table.
    //
    // Two rules on top (M9). A node is named by every module that defines it, so the modules are a union --
    // a newcomer adds its qualified name and never takes another's away (RFC1155-SMI's internet is still
    // SNMPv2-SMI::internet). And a module the node already names is the module it was built from: importing
    // it again -- Net-SNMP's own directory restates the standard set -- must not degrade it, so the known
    // node stands and only learns what it lacked. That is what keeps RFC1213's read-write columns read-write
    // when IP-MIB restates them read-create, and an enumeration a re-read without its convention would lose.
    private static MibNode Fold(MibNode known, MibNode incoming)
    {
        // One OID, two descriptors (M15): the name the MIB knew stays the node's, and the newcomer's becomes an alias,
        // so neither stops resolving -- a vendor module naming mib-2's first arc used to take `system` away.
        MibNode folded = FoldFields(known, incoming);
        string[] aliases = [.. known.Aliases.Concat(incoming.Aliases).Append(incoming.Name).Append(known.Name)
            .Where(name => !string.Equals(name, known.Name, StringComparison.Ordinal)).Distinct(StringComparer.Ordinal)];
        return folded with { Name = known.Name, Aliases = aliases };
    }

    private static MibNode FoldFields(MibNode known, MibNode incoming)
    {
        string[] knownModules = ModulesOf(known), incomingModules = ModulesOf(incoming);
        string modules = string.Join(',', incomingModules.Union(knownModules, StringComparer.Ordinal));
        if (incomingModules.Length > 0 && incomingModules.All(m => knownModules.Contains(m, StringComparer.Ordinal)))
            return known with
            {
                Module = modules,
                Syntax = known.Syntax ?? incoming.Syntax,
                SyntaxName = Pick(known.SyntaxName, incoming.SyntaxName),
                FixedLength = known.FixedLength > 0 ? known.FixedLength : incoming.FixedLength,
                DisplayHint = Pick(known.DisplayHint, incoming.DisplayHint),
                Units = Pick(known.Units, incoming.Units),
                Description = Pick(known.Description, incoming.Description),
                Enumeration = known.Enumeration.Count > 0 ? known.Enumeration : incoming.Enumeration,
                Constraint = Pick(known.Constraint, incoming.Constraint),
                Augments = Pick(known.Augments, incoming.Augments),
                Index = known.Index.Count > 0 ? known.Index : incoming.Index,
                Members = known.Members.Count > 0 ? known.Members : incoming.Members,
                Refinements = known.Refinements.Count > 0 ? known.Refinements : incoming.Refinements,
                DefaultValue = known.DefaultValue ?? incoming.DefaultValue,
                ConditionalGroups = known.ConditionalGroups.Count > 0 ? known.ConditionalGroups : incoming.ConditionalGroups,
            };

        return incoming with
        {
            Module = modules,
            Syntax = incoming.Syntax ?? known.Syntax,
            SyntaxName = Pick(incoming.SyntaxName, known.SyntaxName),
            FixedLength = incoming.FixedLength > 0 ? incoming.FixedLength : known.FixedLength,
            DisplayHint = Pick(incoming.DisplayHint, known.DisplayHint),
            Units = Pick(incoming.Units, known.Units),
            Description = Pick(incoming.Description, known.Description),
            Enumeration = incoming.Enumeration.Count > 0 ? incoming.Enumeration : known.Enumeration,
            Constraint = Pick(incoming.Constraint, known.Constraint),
            Augments = Pick(incoming.Augments, known.Augments),
            Index = incoming.Index.Count > 0 ? incoming.Index : known.Index,
            Members = incoming.Members.Count > 0 ? incoming.Members : known.Members,
            Refinements = incoming.Refinements.Count > 0 ? incoming.Refinements : known.Refinements,
            DefaultValue = incoming.DefaultValue ?? known.DefaultValue,
            ConditionalGroups = incoming.ConditionalGroups.Count > 0 ? incoming.ConditionalGroups : known.ConditionalGroups,
        };
    }

    private static string[] ModulesOf(MibNode node) => node.Module.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string? Pick(string? said, string? known) => string.IsNullOrEmpty(said) ? known : said;

    // ── down: a name becomes a position ────────────────────────────────────────────────────────────

    /// <summary>
    /// The names a typo most likely meant: the descriptors sharing the longest beginning with the one written -- at
    /// least three letters of it, and at least half -- nearest in length first, with what followed it (<c>.0</c>) kept.
    /// Nothing for a descriptor the MIB defines, an OID, or a name too short to say.
    /// </summary>
    /// <remarks>
    /// A prefix, not an edit distance: the corpus is ordered by name nowhere this could use, the BCL has no edit
    /// distance, and the typos an operator makes at a prompt (<c>sysNmae</c>, <c>ifDecsr</c>) keep the name's start.
    /// </remarks>
    /// <param name="name">What the caller wrote.</param>
    public IReadOnlyList<string> Suggest(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        int qualifier = name.IndexOf("::", StringComparison.Ordinal);
        string written = qualifier >= 0 ? name[(qualifier + 2)..] : name;
        int dot = written.IndexOf('.', StringComparison.Ordinal);
        string descriptor = dot >= 0 ? written[..dot] : written;
        string rest = dot >= 0 ? written[dot..] : string.Empty;
        if (descriptor.Length < 3 || char.IsDigit(descriptor[0]) || Find(descriptor) is not null) return [];

        int best = Math.Max(3, (descriptor.Length + 1) / 2);
        var candidates = new List<string>();
        foreach (MibNode node in _nodes)
        {
            int shared = descriptor.AsSpan().CommonPrefixLength(node.Name, CaseInsensitive);
            if (shared < best) continue;
            if (shared > best) { best = shared; candidates.Clear(); }
            candidates.Add(node.Name);
        }

        return [.. candidates
            .Distinct(StringComparer.Ordinal)
            .OrderBy(candidate => Math.Abs(candidate.Length - descriptor.Length))
            .ThenBy(candidate => candidate, StringComparer.Ordinal)
            .Take(3)
            .Select(candidate => candidate + rest)];
    }

    private static readonly IEqualityComparer<char> CaseInsensitive = EqualityComparer<char>.Create(
        static (a, b) => char.ToUpperInvariant(a) == char.ToUpperInvariant(b), static c => char.ToUpperInvariant(c).GetHashCode());

    /// <summary>The exception a name nothing defines is: it, with what it most likely meant (<see cref="Suggest"/>).</summary>
    /// <param name="name">What the caller wrote.</param>
    public SnmpUnknownObjectException Unknown(string name) => new(name, Suggest(name));

    /// <summary>
    /// Resolve a name to its OID. Accepts a bare descriptor (<c>sysDescr</c>), a module-qualified one
    /// (<c>IF-MIB::ifInOctets</c>), either followed by an instance suffix (<c>sysDescr.0</c>,
    /// <c>ifInOctets.3</c>), a dotted OID, which needs no MIB at all, or a <b>path</b> down the tree
    /// (<c>interfaces.ifTable.ifEntry.ifInOctets</c>) — the form an editor or a shell can complete.
    /// </summary>
    /// <param name="name">What the caller wrote.</param>
    /// <param name="oid">What it means.</param>
    /// <returns>Whether it could be resolved.</returns>
    public bool TryResolve(string name, out Oid oid)
    {
        ArgumentNullException.ThrowIfNull(name);
        return TryResolve(name.AsSpan(), out oid);
    }

    /// <inheritdoc cref="TryResolve(string, out Oid)"/>
    public bool TryResolve(ReadOnlySpan<char> name, out Oid oid)
    {
        if (Oid.TryParse(name, null, out oid)) return true;     // already a position

        if (_byNameSpan.TryGetValue(name, out MibNode? exact))
        {
            oid = exact.Oid;
            return true;
        }

        // `ifInOctets.3` — a descriptor with an instance suffix. The split is at the FIRST dot after the
        // module qualifier, because a descriptor never contains one and everything after it is index arcs.
        // Both halves are read as spans: the frozen table answers one, and Oid parses the other.
        int qualifier = name.IndexOf("::", StringComparison.Ordinal);
        int dot = name[(qualifier < 0 ? 0 : qualifier + 2)..].IndexOf('.');
        if (dot < 0) { oid = default; return false; }
        dot += qualifier < 0 ? 0 : qualifier + 2;

        if (dot > 0
            && _byNameSpan.TryGetValue(name[..dot], out MibNode? node)
            && Oid.TryParse(name[(dot + 1)..], null, out Oid instance))
        {
            oid = node.Oid.Concat(instance);
            return true;
        }

        // `interfaces.ifTable.ifEntry.ifInOctets` -- a PATH down the tree, which is how the registration
        // tree reads in an editor, on a command line with completion, and in a configuration. Tried last, so
        // nothing above it changes: a bare descriptor and a descriptor-with-instance still answer without
        // walking anything.
        //
        // Every surface in the SDK turns a written name into an OID through this one method -- the composed
        // configuration, the fluent API, a walk, a table, the naming decorator, the CLI, the module. So a path
        // understood here is a path understood everywhere, which is the whole reason to put it here rather
        // than in a parser beside each of them.
        return TryResolvePath(name, out oid);
    }

    /// <summary>
    /// A dotted path of descriptors, each a child of the one before, optionally ending in instance arcs:
    /// <c>interfaces.ifTable.ifEntry.ifInOctets.3</c>.
    /// </summary>
    /// <remarks>
    /// A path also disambiguates. Thirteen descriptors in the shipped corpus are registered at two different
    /// OIDs by two different modules, and a bare name can only answer with one of them; a path says which.
    /// </remarks>
    private bool TryResolvePath(ReadOnlySpan<char> path, out Oid oid)
    {
        oid = default;
        bool started = false;

        foreach (Range part in path.Split('.'))
        {
            ReadOnlySpan<char> segment = path[part];
            if (segment.IsEmpty) return false;

            if (!started)
            {
                if (!_byNameSpan.TryGetValue(segment, out MibNode? first)) return false;
                oid = first.Oid;
                started = true;
                continue;
            }

            // Once a path has begun, a number is an index arc and a name is a child.
            if (uint.TryParse(segment, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out uint arc)) { oid = oid.Append(arc); continue; }
            if (!TryChild(oid, segment, out oid)) return false;
        }

        return started;
    }

    // The child of `parent` that a descriptor names.
    private bool TryChild(Oid parent, ReadOnlySpan<char> name, out Oid child)
    {
        // The name table answers first: a descriptor is unique across the corpus far more often than not, so
        // a path usually only has to confirm that the node it names really does sit here.
        if (_byNameSpan.TryGetValue(name, out MibNode? known)
            && known.Oid.Length == parent.Length + 1
            && known.Oid.StartsWith(parent))
        {
            child = known.Oid;
            return true;
        }

        // Otherwise the name is registered somewhere else too, and the path is what tells them apart.
        foreach (MibNode node in Under(parent))
            if (node.Oid.Length == parent.Length + 1 && name.SequenceEqual(node.Name))
            {
                child = node.Oid;
                return true;
            }

        child = default;
        return false;
    }

    /// <summary>
    /// A name as an object reference — resolved if this MIB knows it, and carrying the name either way so
    /// the failure is visible rather than silent.
    /// </summary>
    /// <param name="name">A descriptor, a qualified descriptor, or a dotted OID.</param>
    public SnmpObjectReference Reference(string name)
        => TryResolve(name, out Oid oid) ? new SnmpObjectReference(name, oid) : new SnmpObjectReference(name);

    /// <summary>
    /// The node a descriptor names — <c>mib["ifInOctets"]</c>, the currency every builder takes. Throws when no
    /// loaded module defines it, with <see cref="TryGetValue"/> as the soft path: the BCL's indexer contract,
    /// as <see cref="MibSubtree"/>'s and <see cref="MibModule"/>'s own string indexers already keep.
    /// </summary>
    /// <param name="name">The descriptor, bare or module-qualified.</param>
    /// <exception cref="KeyNotFoundException">No loaded MIB defines <paramref name="name"/>.</exception>
    public MibNode this[string name] =>
        Find(name) ?? throw new KeyNotFoundException($"no loaded MIB defines an object named '{name}'");

    /// <summary>
    /// The node an OID falls under — <c>mib[varbind.Oid].Name</c> — as <see cref="Find(Oid)"/> finds it: for an instance, the
    /// object it is an instance of. Throws when no loaded module defines anything above it.
    /// </summary>
    /// <param name="oid">The position.</param>
    /// <exception cref="KeyNotFoundException">No loaded MIB defines <paramref name="oid"/> or an object above it.</exception>
    public MibNode this[Oid oid] =>
        Find(oid) ?? throw new KeyNotFoundException($"no loaded MIB defines {oid} or an object above it");

    /// <summary>The node a descriptor names, if a loaded MIB defines it.</summary>
    /// <param name="name">The descriptor, bare or module-qualified.</param>
    /// <param name="node">The node, when it is defined.</param>
    public bool TryGetValue(string name, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out MibNode? node)
    {
        node = Find(name);
        return node is not null;
    }

    /// <summary>The node a descriptor names, or <see langword="null"/> if this MIB does not know it.</summary>
    /// <param name="name">The descriptor, bare or module-qualified.</param>
    public MibNode? Find(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return _byName.GetValueOrDefault(name);
    }

    // ── up: a position becomes a name ──────────────────────────────────────────────────────────────

    /// <summary>
    /// The node that defines <paramref name="oid"/>, or the nearest one above it.
    /// </summary>
    /// <remarks>
    /// <b>Longest prefix, because an instance is data and not schema.</b> Nothing defines
    /// <c>1.3.6.1.2.1.2.2.1.10.3</c> — the <c>.3</c> is which interface, and the node above it is
    /// <c>ifInOctets</c>. The search is a binary search walked back to the nearest prefix, so the walk is
    /// bounded by the branch it lands in and not by the corpus. Measured under a debugger against the 7036-node
    /// standard corpus: resolving <c>ifInOctets.3</c> takes <b>one</b> prefix probe, and the pathological case
    /// — an OID defined nowhere, sitting just past the whole of <c>ifTable</c> — takes <b>23</b>, walking back
    /// across the 22 columns of <c>ifEntry</c> to land on <c>interfaces</c>.
    /// </remarks>
    /// <param name="oid">The position.</param>
    public MibNode? Find(Oid oid)
    {
        // Each prefix of the OID, longest first, by binary search over the sorted OIDs: O(arcs × log nodes). Walking
        // back from the insertion point instead crossed every sibling subtree between the object and its definition,
        // which in a large corpus was milliseconds per sample.
        ReadOnlySpan<Oid> sorted = _oids;
        ReadOnlySpan<uint> arcs = oid.Arcs;
        for (int length = arcs.Length; length > 0; length--)
            if (sorted.BinarySearch(new Prefix(arcs[..length])) is >= 0 and int at)
                return _nodes[at];

        return null;
    }

    // An OID's leading arcs, compared as an Oid is (arc by arc), without making one: what Find searches for.
    private readonly ref struct Prefix(ReadOnlySpan<uint> arcs) : IComparable<Oid>
    {
        private readonly ReadOnlySpan<uint> _arcs = arcs;

        public int CompareTo(Oid other) => _arcs.SequenceCompareTo(other.Arcs);
    }

    /// <summary>
    /// <paramref name="oid"/> as a person reads it — <c>ifInOctets.3</c>, or the dotted OID when no module
    /// claims it. This is what makes a merged stream of samples legible instead of a wall of digits.
    /// </summary>
    /// <param name="oid">The position.</param>
    public string Describe(Oid oid)
    {
        if (Find(oid) is not { } node) return oid.ToString();

        Oid instance = oid.Suffix(node.Oid);
        return instance.Length == 0 ? node.Name : $"{node.Name}.{instance}";
    }

    /// <summary>
    /// <b><paramref name="value"/> as its object's definition says it reads</b> — the one rendering rule every
    /// surface shares: an enumerated INTEGER by its label (<c>down</c>), an OBJECT IDENTIFIER by the name this
    /// MIB gives it (<c>hrStorageRam</c>, as Net-SNMP prints it), an InetAddress as the address or name it is
    /// (<c>10.0.0.9</c>, <c>fe80::1%4</c>), and everything else by the DISPLAY-HINT of its
    /// textual convention (a <c>PhysAddress</c> as <c>00:1A:2B:…</c>, a <c>DateAndTime</c> as
    /// <c>2026-9-14,13:30:0.0,+2:0</c>), falling back to the value's natural rendering.
    /// </summary>
    /// <remarks>
    /// Rendering is a view and the value stays typed: this answers text, and <see cref="SnmpValue.As{T}"/>
    /// still answers the number. A sample's own <see cref="SnmpVariableSample.ToString()"/> applies the same rule
    /// with no MIB at hand (<see cref="Empty"/>), so only the naming of OID values needs one.
    /// </remarks>
    /// <param name="value">What the agent answered.</param>
    /// <param name="definition">The object's definition, when there is one.</param>
    public string Format(SnmpValue value, MibNode? definition) => value.Type switch
    {
        _ when value.IsException => value.ToString(),
        SmiType.Integer when definition?.Enumeration.FirstOrDefault(named => named.Value == value.AsInt64()) is { } label => label.Name,
        SmiType.OctetString when definition is { Enumeration.Count: > 0 } bits => NamedBits(value.As<System.Collections.BitArray>(), bits.Enumeration),
        SmiType.ObjectIdentifier when value.AsOid() is { Length: > 0 } oid && Find(oid) is not null => Describe(oid),
        // RFC 4001 §3 gives InetAddress no hint, since its octets are read by their number: an address, or a DNS name.
        SmiType.OctetString when definition is { SyntaxName: InetAddress, DisplayHint: null or "" } && value.As<SnmpInetAddress>() is { IsEmpty: false } address => address.ToString(),
        _ => value.ToString(definition?.DisplayHint),
    };

    // INET-ADDRESS-MIB's convention for an address whose type is a sibling object's.
    private const string InetAddress = "InetAddress";

    /// <summary>
    /// <b>The inverse of <see cref="Format(SnmpValue, MibNode?)"/>: text a caller wrote, as the value the object
    /// takes.</b> An enumerated INTEGER takes its label (<c>down</c>) or its number; an OBJECT IDENTIFIER takes a
    /// name this MIB resolves (<c>hrStorageRam</c>) or a dotted OID; an OCTET STRING with a DISPLAY-HINT takes the
    /// text in the hint's form (<see cref="DisplayHint.ParseOctets"/>); everything else encodes by the object's
    /// syntax (<see cref="SnmpValue.From(object?, SmiType?)"/>) — the empty string included, which is how a
    /// DisplayString is cleared.
    /// </summary>
    /// <param name="text">What the caller wrote.</param>
    /// <param name="definition">The object's definition, when there is one; text with none is an OCTET STRING.</param>
    /// <exception cref="FormatException">The text is not a value the object can take; for an enumeration, the message names the labels it can.</exception>
    public SnmpValue Parse(string text, MibNode? definition)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (definition is { Syntax: SmiType.Integer, Enumeration.Count: > 0 } enumerated)
        {
            if (long.TryParse(text, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out long number))
                return SnmpValue.Integer(number);
            return Named(enumerated.Enumeration, text) is { } label
                ? SnmpValue.Integer(label.Value)
                : throw new FormatException($"'{text}' is not a value of {enumerated.Name}: give one of {Labels(enumerated.Enumeration)}");
        }

        // A BITS object (RFC 2578 §7.1.4) takes the bits to set by name or number, in any order, and only the bits it
        // names; it goes out as many octets as its named bits need, high-order bit first (RFC 3417 §8(3)).
        if (definition is { Syntax: SmiType.OctetString, Enumeration.Count: > 0 } bitsOf)
        {
            if (bitsOf.Enumeration.Any(bit => bit.Value is < 0 or >= ushort.MaxValue * 8))
                throw new FormatException($"invalid BITS position in {bitsOf.Name}");
            var bits = new System.Collections.BitArray((int)(bitsOf.Enumeration.Max(bit => bit.Value) / 8 + 1) * 8);
            foreach (string word in text.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                SmiNamedNumber bit = Named(bitsOf.Enumeration, word)
                    ?? (long.TryParse(word, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out long position)
                        ? bitsOf.Enumeration.FirstOrDefault(candidate => candidate.Value == position) : null)
                    ?? throw new FormatException($"'{word}' is not a bit of {bitsOf.Name}: give any of {Labels(bitsOf.Enumeration)}");
                bits[(int)bit.Value] = true;
            }
            return SnmpValue.From(bits, SmiType.OctetString);
        }

        if (definition?.Syntax is SmiType.ObjectIdentifier && !Oid.TryParse(text, out _) && TryResolve(text, out Oid named))
            return SnmpValue.ObjectIdentifier(named);

        // An OCTET STRING whose convention renders it (a MAC as 1x:, a DateAndTime, an address as 1d.1d.1d.1d) takes
        // the text in that form, as Format wrote it; a text-only hint (255a) is the text's UTF-8, as before.
        if (definition is { Syntax: SmiType.OctetString, DisplayHint: { Length: > 0 } hint } && DisplayHint.IsOctetHint(hint))
            return SnmpValue.OctetString(DisplayHint.ParseOctets(hint, text));

        // An InetAddress is the address's own octets, never its dotted text; a DNS name is its characters either way.
        if (definition is { SyntaxName: InetAddress } && SnmpInetAddress.TryParse(text, null, out SnmpInetAddress address))
            return address.ToSnmpValue();

        return SnmpValue.From(text, definition?.Syntax);
    }

    // A label as written, then in any case: `Down` is down.
    private static SmiNamedNumber? Named(IReadOnlyList<SmiNamedNumber> labels, string text)
        => labels.FirstOrDefault(named => string.Equals(named.Name, text, StringComparison.Ordinal))
        ?? labels.FirstOrDefault(named => string.Equals(named.Name, text, StringComparison.OrdinalIgnoreCase));

    private static string Labels(IReadOnlyList<SmiNamedNumber> labels) => string.Join(", ", labels.Select(named => $"{named.Name}({named.Value})"));

    // The bits a BITS value has set, by name; a bit its definition does not name (a newer agent's), by number.
    private static string NamedBits(System.Collections.BitArray bits, IReadOnlyList<SmiNamedNumber> labels)
        => string.Join(", ", Enumerable.Range(0, bits.Length).Where(bit => bits[bit])
            .Select(bit => labels.FirstOrDefault(named => named.Value == bit)?.Name ?? bit.ToString(System.Globalization.CultureInfo.InvariantCulture)));

    /// <summary>A sample's value as its definition says it reads (<see cref="Format(SnmpValue, MibNode?)"/>).</summary>
    /// <param name="sample">The sample; its own definition is used, or this MIB's when it carries none.</param>
    public string Format(SnmpVariableSample sample)
    {
        ArgumentNullException.ThrowIfNull(sample);
        return Format(sample.Value, sample.Definition ?? (sample.Object.IsResolved ? Find(sample.Object.Oid) : Find(sample.Object.Name)));
    }

    /// <summary>
    /// Everything at or beneath <paramref name="root"/>, in tree order — a contiguous run of the sorted
    /// nodes, so it costs one binary search and then a walk.
    /// </summary>
    /// <param name="root">The branch.</param>
    internal IEnumerable<MibNode> Under(Oid root)
    {
        int index = Array.BinarySearch(_oids, root);
        if (index < 0) index = ~index;

        for (; index < _nodes.Length && _oids[index].StartsWith(root); index++)
            yield return _nodes[index];
    }

    /// <summary>The region of the tree at or beneath <paramref name="root"/>.</summary>
    /// <param name="root">Where to root it.</param>
    public MibSubtree Subtree(Oid root) => new(this, root);

    /// <summary>The region beneath a named branch; an empty one when no module defines that name.</summary>
    /// <param name="nameOrOid">A descriptor or a dotted OID.</param>
    public MibSubtree Subtree(string nameOrOid)
        => new(this, TryResolve(nameOrOid, out Oid root) ? root : default);

    /// <summary>
    /// The modules this MIB was built from, by name — the middle rung of provider → module → node.
    /// </summary>
    /// <remarks>
    /// Folded once, on first use, from the modules each node records. The corpus lists every module that
    /// defines a node (<c>IF-MIB,RFC1213-MIB</c>), so an object defined in two appears in both.
    /// </remarks>
    public IReadOnlyDictionary<string, MibModule> Modules => _modules.Value;
}
