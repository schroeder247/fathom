// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Immutable;
using System.Text.Json;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Fathom;

/// <summary>
/// <b>Graph to tree.</b> The one place a <see cref="FathomConfiguration"/> becomes running objects, whether a
/// fluent verb wrote it or a file bound to it.
/// </summary>
/// <remarks>
/// <para>
/// <b>Every section is composed, and the compiler says so.</b> The dispatch below switches over the
/// generated <see cref="FathomConfigurationSection"/> with no discard arm, so adding an
/// <see cref="OptionsSectionAttribute"/> to a new options type stops the build until an arm names what
/// composes it — including "nothing here; something else does" as a named method.
/// </para>
/// <para>
/// <b>One walk settles a device, and everything reads it.</b> The tree, the list of a configuration's targets
/// (<see cref="FathomConfiguration.Declared(FathomConfiguration)"/>) and the validator all walk the graph through
/// <see cref="Walk"/>: the reach words cascade (<see cref="SnmpReach"/>), the policies in force apply
/// (<see cref="FathomPolicies"/>), the watches in force are decided, and a target declared twice in one address
/// space — the same name on the same conversation — is composed once. There is no second walk to disagree with the first.
/// </para>
/// </remarks>
public static class FathomEnvironmentComposition
{
    /// <summary>The whole subtree, when a target names no variables.</summary>
    // The whole tree is iso (1): a branch of 1.3 (iso.org) would leave out iso.std (1.0), where LLDP-MIB lives.
    private static readonly SnmpObjectReference Everything = new(Oid.Parse("1"));

    /// <summary>
    /// Compose the tree a graph describes. The root keeps how it was composed, so when the configuration changes it
    /// composes itself again the same way — keeping every target whose words did not change.
    /// </summary>
    /// <param name="options">The graph.</param>
    /// <param name="mib">How names resolve.</param>
    /// <param name="channels">How a target becomes something readable, given its resilience words and its path in the tree (<c>environment.scope.target</c>).</param>
    /// <param name="clock">The clock the tree polls by; the system clock by default.</param>
    /// <param name="loggers">Where the tree logs, each node under its own path; silent when <see langword="null"/>.</param>
    /// <param name="configuration">The configuration the graph was bound from, so every node holds its own live section; empty when there is none.</param>
    /// <param name="discovered">What a discovered scope's service resolves to right now; nothing when there is no discovery.</param>
    /// <param name="metrics">Where the tree's polls measure themselves; nothing when the host has no meter.</param>
    /// <param name="corpus">The corpus as it stands when the tree composes again; <paramref name="mib"/> for good when <see langword="null"/>.</param>
    /// <param name="resolve">How a named target gets its address — discovery's answer, as it stands; a name stays unresolved when <see langword="null"/>.</param>
    /// <param name="identities">
    /// Where a USM user named by a device is found when the configuration does not declare it — a directory, a
    /// keyring, systemd credentials. The configuration's own declaration wins on a name they both hold: it is the
    /// nearer of the two, as everything nearer wins here.
    /// </param>
    public static FathomEnvironments Compose(
        FathomConfiguration options,
        SnmpMib mib,
        Func<SnmpTarget, FathomTargetResilience, string, ISnmpQueryable> channels,
        TimeProvider? clock = null,
        ILoggerFactory? loggers = null,
        IConfiguration? configuration = null,
        Func<string, IReadOnlyList<System.Net.EndPoint>>? discovered = null,
        FathomMetrics? metrics = null,
        Func<SnmpMib>? corpus = null,
        Func<SnmpTarget, SnmpTarget>? resolve = null,
        Func<IReadOnlyDictionary<string, UsmUser>>? identities = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(mib);
        ArgumentNullException.ThrowIfNull(channels);

        configuration ??= new ConfigurationBuilder().Build();
        Func<string, IReadOnlyList<System.Net.EndPoint>> given = discovered ?? (static _ => []);
        // What the root learned by exploring -- the neighbours of a seed -- answers a Discover before the
        // resolver does; the root does not exist until the first assembly, so the lookup reaches it lazily.
        FathomEnvironments? built = null;
        IReadOnlyList<System.Net.EndPoint> Lookup(string service) => built?.Learned(service) is { } learned ? learned : given(service);
        SnmpAssembly first = Assemble(options, mib, channels, clock, loggers, configuration, Lookup, metrics, resolve, previous: null, identities);
        var root = new FathomEnvironments(first.Environments, mib, configuration)
        {
            Log = loggers?.CreateLogger(FathomLogKind.Category(FathomLogKind.Polls, null)) ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance,
            LastOptions = options,
        };
        built = root;
        root.Discovered = Lookup;
        // Composition is reconciliation: the same walk, handed what stands so it can keep what did not change
        // -- over the corpus as it stands now, so a node whose names changed is composed afresh.
        root.Recomposer = next => Assemble(next, corpus?.Invoke() ?? mib, channels, clock, loggers, configuration, Lookup, metrics, resolve, root, identities);
        return root;
    }

    // A corpus is immutable and has no name of its own; a node composed over one is not the node composed over
    // another, so each instance the composition sees is numbered once, and the number is part of the key.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SnmpMib, System.Runtime.CompilerServices.StrongBox<long>> Identities = new();
    private static long _lastIdentity;

    private static long Identity(SnmpMib mib) => Identities.GetValue(mib, _ => new System.Runtime.CompilerServices.StrongBox<long>(Interlocked.Increment(ref _lastIdentity))).Value;

    /// <summary>One walk of the graph: the environments, sharing target nodes with the previous walk where nothing about them changed.</summary>
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("AOT", "IL3050", Justification = "compiling a policy written as text is what reading the configuration means; a configuration with no When compiles nothing")]
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "the members a policy may name are the target's, listed on SnmpTarget")]
    private static SnmpAssembly Assemble(
        FathomConfiguration options,
        SnmpMib mib,
        Func<SnmpTarget, FathomTargetResilience, string, ISnmpQueryable> channels,
        TimeProvider? clock,
        ILoggerFactory? loggers,
        IConfiguration configuration,
        Func<string, IReadOnlyList<System.Net.EndPoint>> discovered,
        FathomMetrics? metrics,
        Func<SnmpTarget, SnmpTarget>? resolve,
        FathomEnvironments? previous,
        Func<IReadOnlyDictionary<string, UsmUser>>? identities = null)
    {
        if (loggers is not null)
        {
            ILogger unusedLog = loggers.CreateLogger(FathomLogKind.Category(FathomLogKind.Polls, null));
            // Said once, when a definition becomes unused: a shell that adds a policy and then assigns it, or edits
            // something else meanwhile, is told the once, not on every recomposition while it stays so.
            HashSet<string> before = previous?.LastOptions is { } last ? [.. FathomEnvironmentGraphValidator.Unused(last)] : [];
            foreach (string unused in FathomEnvironmentGraphValidator.Unused(options))
                if (!before.Contains(unused)) FathomLog.Unused(unusedLog, unused);
            HashSet<string> doubledBefore = previous?.LastOptions is { } earlier ? [.. FathomEnvironmentGraphValidator.Doubled(earlier)] : [];
            foreach (string doubled in FathomEnvironmentGraphValidator.Doubled(options))
                if (!doubledBefore.Contains(doubled)) FathomLog.Doubled(unusedLog, doubled);
        }

        Composing context = Composing.Of(options, mib, configuration, discovered, resolve, loggers, identities) with
        {
            Identify = previous is null ? static (_, _) => null : previous.Identity,
            Channels = channels,
            Clock = clock,
            Loggers = loggers,
            Metrics = metrics,
            // What the previous walk built, by what built it: a target whose key comes up again is the same node.
            // Two rows that say exactly the same thing are two nodes with one key; they are interchangeable, so
            // the key holds every node that has it and a match takes one.
            Reusable = previous?.TargetNodes.Where(node => node.CompositionKey is not null)
                .GroupBy(node => node.CompositionKey!, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => new Stack<FathomTargetNode>(group), StringComparer.Ordinal),
        };

        IReadOnlyList<FathomEnvironment> environments = [];

        // Ordered by the sections' own declared Order, which is the one thing a schema cannot derive:
        // security before the targets that reference its users, MIB directories before the modules under
        // them. Stated once, on the section.
        foreach (FathomConfigurationSection section in FathomConfigurationSections.InOrder)
        {
            // A switch EXPRESSION, because only an expression is checked for exhaustiveness: a declared member with no
            // arm is CS8509, an error under -warnaserror, so a new [OptionsSection] type -- a new member of the
            // generated enum -- does not compile until an arm names what composes it, "nothing here" included, as a
            // named method. (A switch statement says nothing about a missing case; this was one, and the guarantee
            // its comments described did not hold.) CS8524 is the UNNAMED value -- an integer cast to the enum that
            // is no member -- which is not a design gap, so it alone is suppressed.
#pragma warning disable CS8524
            Action compose = section switch
            {
                // Composed before this method is ever called: the corpus has to exist to resolve the names
                // every other section uses, so it is folded where the MIB service is built.
                FathomConfigurationSection.Mibs => ComposedWithTheMib,

                // Folded into the user table the context holds, before any target that names one is built.
                FathomConfigurationSection.Security => AlreadyFolded,

                // Identification asks the devices once the host is up -- and again on its schedule -- and the tree
                // composes again with the answers (FathomHostedConfiguration): a question to the network, not a node.
                FathomConfigurationSection.Identify => AskedOnceTheHostRuns,

                // A policy composes nothing of its own: it is in force where it is assigned, and applied where a
                // row becomes a target (Walk).
                FathomConfigurationSection.Policies => AppliedWhereAssigned,

                // A resilience pipeline composes nothing of its own either: a target names it, and the channel to
                // that target is made through it (SnmpChannelFactory).
                FathomConfigurationSection.Resilience => AppliedWhereAssigned,

                // The tree: every environment, its scopes and its targets, each target settled by the one walk.
                FathomConfigurationSection.Environments => () => environments = Walk(options, context, Target),

                // The top-level targets are the default environment's, folded there when the graph was bound
                // (FathomConfiguration.Fold), so the Environments arm walks them.
                FathomConfigurationSection.Targets => FoldedIntoTheDefaultEnvironment,

                // A receiver owns a bound socket and is a stream in its own right, not a node of the polled
                // tree: nothing is beneath it and no plan travels to it. ISnmpNotificationReceiverFactory
                // opens them.
                FathomConfigurationSection.Receivers => BoundSeparately,

                // An agent is served, not polled: it is the other end of the conversation, so it has no
                // place in a tree of things this process reads. ISnmpAgentHostFactory binds them.
                FathomConfigurationSection.Agents => BoundSeparately,

                // A watch is not a node: it is a plan the root observes over the targets it is in force at,
                // and the plane that observes it is registered beside the root (AddFathom) so every consumer
                // shares one poll. Which targets it is in force at is decided per target, in the walk.
                FathomConfigurationSection.Watches => ObservedNotComposed,

                // A sink reads the data plane and writes elsewhere -- a store, a log -- so the hosted service starts
                // each one beside the plane (FathomHostedConfiguration); nothing of it is in the tree.
                FathomConfigurationSection.Sinks => ReadFromThePlane,

                // The HTTP surface is mapped by the web host (Fathom.Snmp.AspNetCore's MapFathom), reading this section per
                // request; the tree it serves is the one composed here.
                FathomConfigurationSection.Api => MappedByTheWebHost,

                // NO discard arm, deliberately: a discard would make the expression exhaustive by swallowing the
                // very section this exists to catch.
            };
#pragma warning restore CS8524
            compose();
        }

        return new SnmpAssembly(environments, context.Reused, mib);

        // Named, rather than a discard arm, so the reason is in the code and a future section cannot fall
        // into it by accident.
        static void ComposedWithTheMib() { }
        static void FoldedIntoTheDefaultEnvironment() { }
        static void AlreadyFolded() { }
        static void AppliedWhereAssigned() { }
        static void BoundSeparately() { }
        static void ObservedNotComposed() { }
        static void AskedOnceTheHostRuns() { }
        static void ReadFromThePlane() { }
        static void MappedByTheWebHost() { }
    }

    // ── the one walk ───────────────────────────────────────────────────────────────────────────────

    /// <summary>What every level of the walk needs, and what the walk accumulates.</summary>
    internal sealed record Composing(
        SnmpMib Mib,
        IConfiguration Configuration,
        IReadOnlyDictionary<string, UsmUser> Users,
        IReadOnlyDictionary<string, FathomPolicy> Policies,
        string Version,
        Func<string, IReadOnlyList<System.Net.EndPoint>> Discovered,
        Func<SnmpTarget, SnmpTarget> Resolve,
        ILogger? Audit)
    {
        /// <summary>What a device said it is, when the root has asked it; <see langword="null"/> until then.</summary>
        public Func<string, string, SnmpDeviceIdentity?> Identify { get; init; } = static (_, _) => null;

        public Func<SnmpTarget, FathomTargetResilience, string, ISnmpQueryable>? Channels { get; init; }
        public TimeProvider? Clock { get; init; }
        public ILoggerFactory? Loggers { get; init; }
        public FathomMetrics? Metrics { get; init; }
        public Dictionary<string, Stack<FathomTargetNode>>? Reusable { get; init; }
        public HashSet<FathomTargetNode> Reused { get; } = [];

        /// <summary>The targets composed so far, by identity: one name on one conversation in one address space is composed once.</summary>
        public HashSet<SnmpIdentity> Composed { get; } = [];

        /// <summary>The conversations composed so far, whatever they were named: a row that names nothing joins one of these.</summary>
        public HashSet<SnmpIdentity> Conversations { get; } = [];

        [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("AOT", "IL3050", Justification = "compiling a policy written as text is what reading the configuration means")]
        [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "the members a policy may name are the target's, listed on SnmpTarget")]
        public static Composing Of(
            FathomConfiguration options,
            SnmpMib mib,
            IConfiguration configuration,
            Func<string, IReadOnlyList<System.Net.EndPoint>>? discovered,
            Func<SnmpTarget, SnmpTarget>? resolve,
            ILoggerFactory? loggers,
            Func<IReadOnlyDictionary<string, UsmUser>>? identities = null)
        {
            IReadOnlyDictionary<string, UsmUser> users = FathomEnvironmentComposition.Users(options.Security, identities);
            return new Composing(
                mib,
                configuration,
                users,
                FathomPolicies.Compile(options, users),
                FathomEnvironmentComposition.Version(options),
                discovered ?? (static _ => []),
                resolve ?? (static target => target),
                loggers?.CreateLogger(FathomLogKind.Category(FathomLogKind.Rules, null)));
        }
    }

    /// <summary>A target's identity within its address space: the environment, the endpoint, the credential and its name (case aside) — never its timing words. Without a name, the conversation alone.</summary>
    internal readonly record struct SnmpIdentity(string Environment, string EndPoint, SnmpVersion Version, ProtectedSecret Community, string? User, string? Context, string? Name);

    /// <summary>
    /// One level of the path above a device: what it assigns and exempts, where it is in the configuration, its
    /// cadence words, and what to call it when asked where a word came from (<c>environment lab</c>,
    /// <c>scope lab/dc-a</c>, <c>target row</c>).
    /// </summary>
    internal readonly record struct Level(IList<string> Policies, IList<string> Exempt, string Here, TimeSpan? Interval = null, TimeSpan? Stagger = null, string? Origin = null);

    /// <summary>
    /// A branch as one level declared it, carrying the section it was written in so the branch's own
    /// <see cref="IFathomNode.Configuration"/> points where an operator would go to change it.
    /// </summary>
    internal readonly record struct Declared(SnmpVariableOptions Variable, IConfiguration? Section, string Here);

    /// <summary>One device, settled: everything the walk decided about it before a node is built.</summary>
    /// <param name="Environment">The address space it is in.</param>
    /// <param name="Parent">The dotted path of the level above it.</param>
    /// <param name="Here">Where its row is in the configuration.</param>
    /// <param name="Row">Its row.</param>
    /// <param name="Inherited">The branches the levels above it watch.</param>
    /// <param name="Reach">The reach words as the tree settled them.</param>
    /// <param name="Shaped">The device as the policies in force left it.</param>
    /// <param name="Levels">The path above it, for the branches' own assignments.</param>
    /// <param name="Section">Its live section of the configuration.</param>
    internal sealed record SnmpSettled(
        string Environment,
        string Parent,
        string Here,
        SnmpTargetOptions Row,
        IReadOnlyList<Declared> Inherited,
        SnmpReach Reach,
        FathomShaping Shaped,
        ImmutableList<Level> Levels,
        IConfiguration Section)
    {
        /// <summary>The Discover service that found it, for a target nobody declared; <see langword="null"/> for a declared row.</summary>
        public string? Discovery { get; init; }

        /// <summary>What it pulls and at what cadence (<see cref="FathomEnvironmentComposition.Pulls(Composing, SnmpSettled, SnmpTarget)"/>), when the read-back asked; empty in the tree's own walk.</summary>
        public IReadOnlyList<Pulled> Pulls { get; init; } = [];
    }

    /// <summary>
    /// The walk: every environment, its scopes and its rows, each row settled — reach cascaded, policies
    /// applied, identity checked — and handed to <paramref name="leaf"/>, which makes of it
    /// what the caller wants: a node for the tree, a listing for the configuration.
    /// </summary>
    internal static IReadOnlyList<FathomEnvironment> Walk(FathomConfiguration options, Composing context, Func<SnmpSettled, Composing, FathomTargetNode?> leaf)
    {
        // A graph written without the container -- by hand, then composed -- folds its top-level targets here.
        FathomConfiguration.Fold(options);
        List<FathomEnvironment> environments = [];
        foreach ((string key, FathomEnvironmentOptions environment) in options.Environments)
        {
            string name = environment.Name ?? key;
            string here = $"Fathom:Environments:{key}";
            IConfiguration section = context.Configuration.GetSection(ConfigurationPath.Combine("Environments", key));
            ImmutableList<Level> levels = [new Level(environment.Policies, environment.Exempt, here, environment.Interval, environment.Stagger, $"environment {name}")];
            List<IFathomNode> children = Children(environment, [], name, key, name, here, section, SnmpReach.Of(environment, $"environment {name}"), Branches([], environment.Variables, section, here), levels, context, leaf);
            environments.Add(new FathomEnvironment(children, Overrides(environment.Interval, environment.Stagger), context.Mib, name, section));
        }

        return environments;
    }

    /// <summary>The scopes, rows and discovered rows beneath one level, each settled with the words the level cascades.</summary>
    private static List<IFathomNode> Children(
        IFathomScopeWords level,
        IReadOnlyList<ScopeKey> carried,
        string environment,
        string environmentKey,
        string path,
        string here,
        IConfiguration section,
        SnmpReach reach,
        IReadOnlyList<Declared> variables,
        ImmutableList<Level> levels,
        Composing context,
        Func<SnmpSettled, Composing, FathomTargetNode?> leaf)
    {
        List<IFathomNode> children = [];

        foreach ((string key, FathomScopeOptions scope, IConfiguration scopeSection, string scopeHere, IReadOnlyList<ScopeKey> below) in Arrange(level.Scopes, carried, section, here))
        {
            string name = scope.Name ?? key;
            string origin = $"scope {Path(path, name).Replace('.', '/')}";
            children.Add(FathomScope.Of(
                name,
                Children(
                    scope, below, environment, environmentKey, Path(path, name), scopeHere, scopeSection,
                    SnmpReach.Of(scope, origin).Over(reach),
                    Branches(variables, scope.Variables, scopeSection, scopeHere),
                    levels.Add(new Level(scope.Policies, scope.Exempt, scopeHere, scope.Interval, scope.Stagger, origin)),
                    context, leaf),
                Overrides(scope.Interval, scope.Stagger),
                context.Mib,
                scopeSection));
        }

        // A row keyed by its address alone is the device by its conversation, so it joins a named row at the same
        // conversation wherever the keys happen to sort: the named rows settle first.
        foreach ((string key, SnmpTargetOptions row) in level.Targets.OrderBy(pair => pair.Value.Anonymous(pair.Key)))
        {
            string rowHere = $"{here}:Targets:{key}";
            if (Settle(key, row, environment, environmentKey, path, rowHere, section.GetSection(ConfigurationPath.Combine("Targets", key)), reach, variables, levels, context) is { } settled
                && leaf(settled, context) is { } node)
                children.Add(node);
        }

        // Discovered targets, after the declared ones: whatever the service resolves to right now, each spoken
        // to with the words the Discover block gives, settled exactly as a declared row is.
        if (level.Discover is { Service.Length: > 0 } discover)
        {
            IConfiguration discoverSection = section.GetSection("Discover");
            foreach (System.Net.EndPoint endpoint in context.Discovered(discover.Service))
                if (Discovered(discover, endpoint) is var found && Settle(found.Address, found, environment, environmentKey, path, $"{here}:Discover", discoverSection, reach, variables, levels, context) is { } settled
                    && leaf(settled with { Discovery = discover.Service }, context) is { } node)
                    children.Add(node);
        }

        return children;
    }

    /// <summary>
    /// A scope key as it was written, with the part of its path still to descend: <c>east/rack-3</c> under an
    /// environment is <c>rack-3</c> still to place once the walk is inside <c>east</c>.
    /// </summary>
    /// <param name="Rest">The path left to descend, its segments separated by <see cref="FathomScopePath.Separator"/>.</param>
    /// <param name="Scope">The scope the key declares.</param>
    /// <param name="Section">The section the key was written in.</param>
    /// <param name="Here">Where the key is in the configuration, for a problem to name.</param>
    internal readonly record struct ScopeKey(string Rest, FathomScopeOptions Scope, IConfiguration Section, string Here);

    /// <summary>
    /// <b>A scope's name is its path.</b> The scopes beneath one level, each with the keys that belong further down:
    /// <c>Scopes: { east: {...}, east/rack-3: {...} }</c> composes exactly as <c>east</c> holding <c>rack-3</c>, so a
    /// deep tree is written flat. A level a path passes through but nobody declared says nothing and costs nothing,
    /// as an undeclared word does; it is there so the tree has the shape the paths describe. Levels keep the order
    /// the configuration lists their keys in, a level appearing where its first key does.
    /// </summary>
    private static List<(string Key, FathomScopeOptions Scope, IConfiguration Section, string Here, IReadOnlyList<ScopeKey> Below)> Arrange(
        IDictionary<string, FathomScopeOptions> declared, IReadOnlyList<ScopeKey> carried, IConfiguration section, string here)
    {
        IEnumerable<ScopeKey> keys = declared
            .Select(pair => new ScopeKey(pair.Key, pair.Value, section.GetSection(ConfigurationPath.Combine("Scopes", pair.Key)), $"{here}:Scopes:{pair.Key}"))
            .Concat(carried);

        return [.. keys
            .GroupBy(key => FathomScopePath.Head(key.Rest), StringComparer.OrdinalIgnoreCase)
            .Select(level =>
            {
                ScopeKey? own = level.Cast<ScopeKey?>().FirstOrDefault(key => !FathomScopePath.IsPath(key!.Value.Rest));
                List<ScopeKey> below = [.. level
                    .Where(key => FathomScopePath.IsPath(key.Rest))
                    .Select(key => key with { Rest = FathomScopePath.Tail(key.Rest) })];
                return own is { } declaredHere
                    ? (level.Key, declaredHere.Scope, declaredHere.Section, declaredHere.Here, (IReadOnlyList<ScopeKey>)below)
                    : (level.Key, new FathomScopeOptions(), section.GetSection(ConfigurationPath.Combine("Scopes", level.Key)), $"{here}:Scopes:{level.Key}", below);
            })];
    }

    /// <summary>One row, settled; <see langword="null"/> when a policy denies it or the device was already composed in this address space.</summary>
    private static SnmpSettled? Settle(
        string key,
        SnmpTargetOptions row,
        string environment,
        string environmentKey,
        string parent,
        string here,
        IConfiguration section,
        SnmpReach above,
        IReadOnlyList<Declared> inherited,
        ImmutableList<Level> levels,
        Composing context)
    {
        // The row's own words beat what the levels above said; a word the row leaves unsaid is the nearest
        // level's -- one cascade, for every reach word.
        SnmpReach reach = SnmpReach.Of(row).Over(above);
        // A named target resolves through discovery: the address the name resolved to is part of what settles
        // the device, so a name that now points elsewhere settles afresh.
        SnmpTarget settled = context.Resolve(ToTarget(key, row, context.Users, reach));
        // What the device said it is, once asked: a fact a policy may select on (Implements, Vendor, Model),
        // carried on the target like a label, and part of what makes the node the node.
        if (context.Identify(environment, settled.Name) is { } known) settled = settled with { Identity = known };

        // The tree settled the device; the policies in force here enforce over it, root first.
        ImmutableList<Level> path = levels.Add(new Level(row.Policies, row.Exempt, here, row.Interval, row.Stagger, SnmpReach.Row));
        IReadOnlyList<FathomPolicy> inForce = FathomPolicies.InForce(context.Policies, path.Select(level => (level.Policies, level.Exempt, level.Here)), here);
        FathomShaping shaped = FathomPolicies.Apply(inForce, settled, ToResilience(reach), context.Audit);
        if (shaped.Denied)
        {
            if (context.Audit is { } audit) FathomLog.PolicyDenied(audit, shaped.Applied[^1], settled.Name);
            return null;
        }

        // Composed once per address space, at the first place it was declared. Without this, three rows naming
        // one device built three nodes on three channels and polled the box three times -- and every one of
        // them reported the same values, so nothing downstream could tell there was a problem. Identity is the
        // conversation -- where, which version, which credential -- never the timing words.
        //
        // And a name is part of what a target is (SnmpTarget's equality compares it), so two rows the configuration
        // names differently are two targets even on one address -- two views of one agent, each reachable by
        // its name. Collapsing by address alone dropped the later name, its variables and its watches, silently.
        // A row that names nothing (a discovered address, a row with only an Address) is the device by its
        // conversation alone: it joins whatever is already composed there rather than polling it again.
        SnmpTarget target = shaped.Target;
        var conversation = new SnmpIdentity(environmentKey, target.EndPoint.ToString() ?? string.Empty, target.Version, target.Community, target.User?.UserName, target.User?.ContextName, null);
        if (row.Anonymous(key) ? !context.Conversations.Add(conversation) : !context.Composed.Add(conversation with { Name = target.Name.ToUpperInvariant() })) return null;
        context.Conversations.Add(conversation);

        return new SnmpSettled(environment, parent, here, row, inherited, reach, shaped, path, section);
    }

    /// <summary>The node one settled device becomes — kept from the previous composition when nothing about it changed.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "every branch becomes a child of the node, which disposes its children")]
    private static FathomTargetNode? Target(SnmpSettled settled, Composing context)
    {
        SnmpTarget target = settled.Shaped.Target;
        string path = Path(settled.Parent, target.Name);

        // The same words at the same place, under the same users and policies, the same watches in force, are
        // the same node -- kept as it is, its polls untouched. Anything else composes afresh. The node keeps the
        // words' SHA-256, never the words: they hold its community, and through the version every user's
        // passphrase, and a node lives as long as the tree does. A digest is all an equality needs.
        string key = Digest($"{path}|{JsonSerializer.Serialize(settled.Row, FathomConfigurationJson.Default.SnmpTargetOptions)}"
            + $"|{JsonSerializer.Serialize((IList<SnmpVariableOptions>)[.. settled.Inherited.Select(one => one.Variable), .. settled.Shaped.Variables], FathomConfigurationJson.Default.IListSnmpVariableOptions)}"
            + $"|{Describe(settled.Reach)}|{context.Version}|mib{Identity(context.Mib)}|at{target.Resolved}"
            + $"|policies:{string.Join(',', settled.Shaped.Applied)}|armed:{string.Join(',', settled.Shaped.Armed.Select(policy => policy.Name))}"
            + $"|{settled.Shaped.Cadence}|id:{target.Identity}");
        if (context.Reusable is { } reusable && reusable.TryGetValue(key, out Stack<FathomTargetNode>? same) && same.TryPop(out FathomTargetNode? kept))
        {
            context.Reused.Add(kept);
            return kept;
        }

        SnmpMib mib = context.Mib;
        TimeProvider? clock = context.Clock;

        // One channel for the target, shared by every variable beneath it -- which is what lets a target's
        // branches batch into one PDU rather than one datagram each. Named by its path, environment first, so
        // the factory can mint it over the environment's own sockets when it has them.
        ISnmpQueryable reached = (context.Channels ?? throw new InvalidOperationException("the walk was asked for nodes without a way to reach them"))(target, settled.Shaped.Resilience, path);
        ISnmpQueryable channel = reached;
        // Its reads are logged where it is built, under its own path, so instrumentation arrives by composition.
        if (context.Loggers is { } loggers)
            channel = channel.Logged(loggers.CreateLogger(FathomLogKind.Category(FathomLogKind.Reads, path)), target.Name);

        IReadOnlyList<Pulled> polled = Pulls(context, settled, target);

        List<SnmpVariableScope> branches = [];
        // One branch per object, ordered by OID, never by declaration or by name: configuration keys arrive sorted as
        // text, where "ifTable" precedes "system" and "1.10" precedes "1.9" -- an ordering that is neither the
        // operator's nor the tree's, and which would make a tree's shape depend on its names.
        foreach ((SnmpObjectReference reference, Declared one, FathomPollOverrides? enforced) in polled
            .SelectMany(entry => entry.Declared.Variable.Objects.Select(@object => (Reference: mib.Resolve(SnmpObjectReference.FromString(@object)), entry.Declared, entry.OnVariable)))
            // One object is one branch however many levels named it, and it takes the nearest one's words --
            // the levels arrive outermost first, so the nearest is the last to speak.
            .GroupBy(entry => entry.Reference.Oid)
            .Select(same => same.Last())
            .OrderBy(entry => entry.Reference.Oid))
        {
            branches.Add(new SnmpVariableScope(
                reference,
                channel,
                Overrides(one.Variable.Interval, one.Variable.Stagger),
                clock,
                mib,
                one.Section,
                enforced ?? settled.Shaped.Cadence));
        }

        var node = new FathomTargetNode(
            target,
            channel,
            branches.Count > 0 ? [.. branches] : [new SnmpVariableScope(Everything, channel, null, clock, enforced: settled.Shaped.Cadence)],
            Overrides(settled.Row.Interval, settled.Row.Stagger),
            clock,
            mib,
            context.Loggers,
            path,
            settled.Section,
            context.Metrics)
        { CompositionKey = key, Wire = reached as ISnmpChannel, LeaveOpen = true, Resilience = settled.Shaped.Resilience };      // the root's, which closes its channel
        node.Composed(FathomPull.Settle(polled.Select(entry => entry.Declared.Variable), mib), settled.Shaped.Cadence, settled.Shaped.Armed,
            InForce(settled, polled));
        return node;
    }

    /// <summary>
    /// <b>What a settled device pulls, and at what cadence</b>: every level's variables unioned with its own and what a
    /// policy appended, less the ones a policy denies, each with the cadence a policy enforces on it -- one assigned on
    /// the variable itself over the ones in force at the device. The tree polls by this, and the read-back reports it,
    /// so "how often is this asked" has one answer.
    /// </summary>
    internal static IReadOnlyList<Pulled> Pulls(Composing context, SnmpSettled settled, SnmpTarget target)
    {
        IReadOnlyList<Declared> variables = [
            .. Branches(settled.Inherited, settled.Row.Variables, settled.Section, settled.Here),
            .. settled.Shaped.Variables.Select(appended => new Declared(appended, null, $"{settled.Here}:Variables")),
        ];

        List<Pulled> polled = [];
        foreach (Declared one in variables)
        {
            IReadOnlyList<FathomPolicy> onVariable = FathomPolicies.InForce(
                context.Policies,
                settled.Levels.Add(new Level(one.Variable.Policies, one.Variable.Exempt, one.Here)).Select(level => (level.Policies, level.Exempt, level.Here)), one.Here);
            (FathomPollOverrides? enforced, bool denied, string? by) = FathomPolicies.ApplyToBranch(onVariable, target);
            if (denied) continue;
            // The variable's own policy over the device's, as the branch is built (SnmpVariableScope's enforced word).
            (TimeSpan? interval, string? intervalBy) = enforced?.Interval is { } own
                ? ((TimeSpan?)own, by)
                : settled.Shaped.Cadence?.Interval is { } device
                    ? ((TimeSpan?)device, settled.Shaped.SetBy.GetValueOrDefault(nameof(FathomPollOverrides.Interval)) ?? "a policy")
                    : (one.Variable.Interval, (string?)null);
            polled.Add(new Pulled(one, enforced, interval, intervalBy));
        }

        return polled;
    }

    /// <summary>One variable a device pulls, with the cadence in force on it.</summary>
    /// <param name="Declared">The variable, where it was declared.</param>
    /// <param name="OnVariable">The cadence the policies assigned to the variable itself enforce, or <see langword="null"/>.</param>
    /// <param name="Interval">The interval it is pulled at: a policy's when one enforces it, else the variable's own, else the tree's (<see langword="null"/>).</param>
    /// <param name="IntervalBy">The policy that enforces <paramref name="Interval"/>, <c>policy fast</c>; <see langword="null"/> when none does.</param>
    internal readonly record struct Pulled(Declared Declared, FathomPollOverrides? OnVariable, TimeSpan? Interval, string? IntervalBy);

    /// <summary>
    /// <b>What is in force at a settled device, each with the level that put it there</b>: the variables it pulls, a
    /// declared one by the level whose section holds it and an appended one by the policy that appended it, then the
    /// policies applied and armed, each by the nearest level that assigns it.
    /// </summary>
    internal static IReadOnlyList<FathomInForce> InForce(SnmpSettled settled, IEnumerable<Pulled> variables)
    {
        List<FathomInForce> inForce = [];
        foreach (Pulled pulled in variables)
        {
            Declared declared = pulled.Declared;
            SnmpVariableOptions variable = declared.Variable;
            string at = declared.Section is null
                ? variable.Objects.Select(@object => settled.Shaped.SetBy.GetValueOrDefault($"Variables:{@object}")).FirstOrDefault(said => said is not null) ?? "a policy"
                : settled.Levels.LastOrDefault(level => declared.Here.StartsWith(level.Here + ":", StringComparison.OrdinalIgnoreCase)) is { Origin: { } origin } ? origin : declared.Here;
            inForce.Add(new FathomInForce(FathomInForceKind.Variable, variable.Name ?? variable.Objects.FirstOrDefault() ?? string.Empty, at)
            {
                Objects = [.. variable.Objects],
                Interval = pulled.Interval,
                IntervalBy = pulled.IntervalBy,
            });
        }

        foreach (string policy in settled.Shaped.Applied)
            inForce.Add(new FathomInForce(FathomInForceKind.Policy, policy, AssignedAt(settled.Levels, policy)));
        foreach (FathomPolicy armed in settled.Shaped.Armed)
            inForce.Add(new FathomInForce(FathomInForceKind.Policy, armed.Name, AssignedAt(settled.Levels, armed.Name)) { Armed = true });
        return inForce;
    }

    /// <summary>The nearest level on a device's path that assigns a policy; one no level assigns was assigned on a variable.</summary>
    internal static string AssignedAt(ImmutableList<Level> levels, string policy)
        => levels.LastOrDefault(level => level.Policies.Contains(policy, StringComparer.OrdinalIgnoreCase)) is { Origin: { } at } ? at : "a variable";

    /// <summary>Every target a graph declares, at whatever depth, settled exactly as the tree settles them — without building the tree.</summary>
    /// <param name="options">The graph.</param>
    internal static IEnumerable<(SnmpTarget Target, FathomTargetResilience Resilience)> Targets(FathomConfiguration options)
    {
        List<(SnmpTarget, FathomTargetResilience)> targets = [];
        Composing context = Composing.Of(options, SnmpMib.Default, new ConfigurationBuilder().Build(), null, null, null);
        Walk(options, context, (settled, _) =>
        {
            targets.Add((settled.Shaped.Target, settled.Shaped.Resilience));
            return null;
        });
        return targets;
    }

    /// <summary>
    /// Every target a graph declares, settled exactly as the tree settles them, with what settled it — the reach
    /// words' origins, the policies' provenance, why each watch is in force — and the path it sits at.
    /// </summary>
    /// <param name="options">The graph.</param>
    /// <param name="mib">How names resolve.</param>
    /// <param name="discovered">
    /// What each Discover answers now -- the running tree's own lookup (<see cref="FathomEnvironments.Discovered"/>) --
    /// so the targets a sweep, a service or an exploration found are settled beside the declared ones.
    /// </param>
    internal static IReadOnlyList<(string Path, SnmpSettled Settled)> Settled(FathomConfiguration options, SnmpMib mib, Func<string, IReadOnlyList<System.Net.EndPoint>>? discovered = null)
    {
        List<(string, SnmpSettled)> settled = [];
        Composing context = Composing.Of(options, mib, new ConfigurationBuilder().Build(), discovered, null, null);
        Walk(options, context, (one, composing) =>
        {
            one = one with { Pulls = Pulls(composing, one, one.Shaped.Target) };
            // The tree's separators become slashes, never the dots in a name (an address, a host name): 10.0.0.1 stays itself.
            settled.Add((one.Parent.Length == 0 ? one.Shaped.Target.Name : $"{one.Parent.Replace('.', '/')}/{one.Shaped.Target.Name}", one));
            return null;
        });
        return settled;
    }

    // What every target's composition depends on beyond its own words: the users it may name and the policies
    // that shape every target whatever its row says. Change any and no target is the node it was. As a
    // digest, computed once a composition, so every target's key carries sixty-four characters of it rather than
    // the sections themselves -- the Security section's passphrases included.
    private static string Version(FathomConfiguration options)
        => Digest(JsonSerializer.Serialize(options.Security, FathomConfigurationJson.Default.SnmpSecurityOptions)
           + JsonSerializer.Serialize(options.Policies, FathomConfigurationJson.Default.IDictionaryStringFathomPolicyOptions)
           + options.Policies.Values.Count(policy => policy.Condition is not null)
           + options.Policies.Values.Count(policy => policy.ObservedCondition is not null)
           + JsonSerializer.Serialize(options.Resilience, FathomConfiguration.DataOf<IDictionary<string, FathomResilienceOptions>>())
           + options.Resilience.Values.Count(resilience => resilience.Strategies is not null));

    private static string Digest(string words) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(words)));

    /// <summary>The reach words as text, for the key that decides whether a node is the one composed before.</summary>
    private static string Describe(SnmpReach reach)
        => $"{reach.Community}|{reach.Version}|{reach.User}|{reach.Port}|{reach.Timeout}|{reach.Retries}|{reach.MaxRepetitions}|{reach.Deadline}|{reach.InFlight}|{reach.Rate}|{reach.ResilienceText}"
           + (reach.Breaker is { } b ? $"|{b.FailureRatio}/{b.MinimumThroughput}/{b.SamplingDuration}/{b.BreakDuration}" : "|");

    /// <summary>
    /// <b>Branches union.</b> What a level watches is added to what the levels above it watch, because "which
    /// objects does this device have" is a question whose answer is a set: a device is a switch <i>and</i>
    /// PoE-capable <i>and</i> an edge device, and it has the objects of all three. A set-valued fact takes as
    /// many sources as care to speak and needs no precedence between them, which is exactly why it may be
    /// said at any level without anyone having to know where the others were said.
    /// </summary>
    /// <remarks>
    /// A prefix stated at more than one level is still one branch, and it takes the words of the nearest
    /// level that stated it — the same rule every other word follows. Restating a prefix is therefore how a
    /// level re-paces a branch, never how it removes one: subtraction is not something a union can express,
    /// and a branch a device does not implement answers <c>noSuchObject</c> and costs one exchange.
    /// </remarks>
    internal static IReadOnlyList<Declared> Branches(
        IReadOnlyList<Declared> above, IList<SnmpVariableOptions> mine, IConfiguration section, string here)
        => mine.Count == 0
            ? above
            : [.. above, .. mine.Select((variable, index) => new Declared(
                variable,
                section.GetSection(ConfigurationPath.Combine("Variables", index.ToString(System.Globalization.CultureInfo.InvariantCulture))),
                $"{here}:Variables:{index}"))];

    /// <summary>A discovered endpoint as the target it becomes: named by where it is, spoken to with the block's words.</summary>
    private static SnmpTargetOptions Discovered(FathomDiscoverOptions discover, System.Net.EndPoint endpoint)
    {
        string address = endpoint switch
        {
            System.Net.IPEndPoint ip when ip.Port is 0 or SnmpAddress.DefaultPort && ip.AddressFamily is System.Net.Sockets.AddressFamily.InterNetwork => ip.Address.ToString(),
            System.Net.IPEndPoint ip when ip.Port is 0 => $"[{ip.Address}]",
            System.Net.DnsEndPoint dns when dns.Port is 0 or SnmpAddress.DefaultPort => dns.Host,
            System.Net.DnsEndPoint dns => $"{dns.Host}:{dns.Port}",
            Microsoft.Extensions.ServiceDiscovery.UriEndPoint uri => uri.Uri.IsDefaultPort || uri.Uri.Port is 0 or SnmpAddress.DefaultPort ? uri.Uri.Host : $"{uri.Uri.Host}:{uri.Uri.Port}",
            _ => endpoint.ToString() ?? string.Empty,
        };
        var target = new SnmpTargetOptions
        {
            Address = address,
            Name = address,
            Version = discover.Version,
            Community = discover.Community,
            User = discover.User,
            Channel = discover.Channel,
        };

        // Every label the source carries reaches every device it found: a sweep names addresses, and an
        // address says nothing about what a device is for. The labels are how a range becomes selectable
        // without anyone naming one of its members.
        foreach ((string key, string? value) in discover.Tags) target.Tags[key] = value ?? string.Empty;

        return target;
    }

    /// <summary>The breaker a configuration's words describe, as the value record the wire carries.</summary>
    /// <param name="options">The words; <see langword="null"/> for no breaker.</param>
    public static FathomBreaker? ToBreaker(FathomBreakerOptions? options)
        => options is null ? null : new FathomBreaker(options.FailureRatio, options.MinimumThroughput, options.SamplingDuration, options.BreakDuration);

    /// <summary>The tree's own path, dotted: what names a node's log categories.</summary>
    private static string Path(string parent, string name) => $"{parent}.{name}";

    // ── the pull, and the watches ──────────────────────────────────────────────────────────────────

    /// <summary>Whether anything is polled: a variable declared on some level of some environment, or one a policy appends.</summary>
    /// <param name="options">The configuration.</param>
    public static bool Pulls(FathomConfiguration options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.Policies.Values.Any(policy => policy.Add?.Variables.Any(Names) is true)
            || options.Environments.Values.Any(Declares);

        static bool Names(SnmpVariableOptions variable) => variable.Objects.Count > 0;
        static bool Declares(IFathomScopeWords level)
            => level.Variables.Any(Names)
               || level.Targets.Values.Any(target => target.Variables.Any(Names))
               || level.Scopes.Values.Any(Declares);
    }

    /// <summary>
    /// The watches a configuration declares, read: each <c>Where</c> and each rule compiled, so a predicate that does
    /// not parse fails at composition rather than at the first sample. A rule logs on the samples its watch admits.
    /// </summary>
    /// <param name="options">The configuration.</param>
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Only a configuration that declares a predicate as text compiles code; a configuration without one runs none. Under Native AOT a watch is a lambda.")]
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Only a configuration that declares a predicate as text binds members by name; the members it may name are the sample's, listed in FathomPredicates.")]
    public static IReadOnlyList<FathomWatch> Watches(FathomConfiguration options)
    {
        ArgumentNullException.ThrowIfNull(options);
        List<FathomWatch> watches = [];
        foreach ((string name, FathomWatchOptions watch) in options.Watches.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            Func<SnmpVariableSample, bool>? where = null;
            if (watch.Where is { Length: > 0 } text)
            {
                try { where = FathomPredicates.Compile(text); }
                catch (ArgumentException failed) { throw new InvalidOperationException($"Fathom:Watches:{name}:Where: '{text}' is not a predicate over a sample: {failed.Message}", failed); }
            }

            if (watch.Rule is { } rule) where = where is null ? rule : (sample => where(sample) && rule(sample));
            var admitted = new FathomWatch(name, where, [.. watch.Sinks], []);
            watches.Add(admitted with
            {
                Rules = [.. watch.Rules
                    .Select(text => FathomLogRule.Parse(text.When, text.Level, text.Message))
                    .Select(one => one with { When = sample => admitted.Admits(sample) && one.When(sample) })],
            });
        }

        return watches;
    }

    /// <summary>The rules every watch declares on the data, compiled here — so a typo fails at composition, not at the first sample — for the plane to apply.</summary>
    /// <param name="options">The configuration.</param>
    public static IReadOnlyList<FathomLogRule> Rules(FathomConfiguration options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return [.. Watches(options).SelectMany(watch => watch.Rules)];
    }

    // ── the users, and a row as a target ───────────────────────────────────────────────────────────

    /// <summary>The USM users a security section declares, by name, each localized once.</summary>
    /// <param name="security">The section; none when <see langword="null"/>.</param>
    /// <param name="identities">Where a name the configuration does not declare is looked for; the configuration wins on a name in both.</param>
    public static IReadOnlyDictionary<string, UsmUser> Users(SnmpSecurityOptions? security, Func<IReadOnlyDictionary<string, UsmUser>>? identities = null)
    {
        IReadOnlyDictionary<string, UsmUser> declared = Documented(security);
        if (identities?.Invoke() is not { Count: > 0 } elsewhere) return declared;

        // The configuration is the nearer of the two: a user it declares is the one used, and the store answers
        // for every name it does not -- which is how a passphrase lives in a directory and never in a plan.
        var users = new Dictionary<string, UsmUser>(declared, StringComparer.Ordinal);
        foreach ((string name, UsmUser user) in elsewhere) users.TryAdd(name, user);
        return users;
    }


    private static Dictionary<string, UsmUser> Documented(SnmpSecurityOptions? security)
        // A dictionary, so a name meaning two different users is refused where the key is added rather than
        // by a check somebody has to remember to write.
        => (security?.Users ?? []).ToDictionary(
            user => user.Name,
            user => UsmUsers.Define(user.Name, define =>
            {
                // A key outright where the configuration gives one, the passphrase it came from otherwise.
                if (user.Auth is not AuthProtocol.None && user.AuthKey is { Length: > 0 } authKey) define.WithAuthKey(user.Auth, authKey);
                else if (user.Auth is not AuthProtocol.None) define.WithAuth(user.Auth, user.AuthPassword ?? string.Empty);
                if (user.Priv is not PrivProtocol.None && user.PrivKey is { Length: > 0 } privKey) define.WithPrivKey(user.Priv, privKey);
                else if (user.Priv is not PrivProtocol.None) define.WithPriv(user.Priv, user.PrivPassword ?? string.Empty);
            }),
            StringComparer.Ordinal);

    /// <summary>The resilience words the tree settled for a row: its breaker, deadline, limits and named pipelines.</summary>
    /// <param name="reach">The reach words, the row's over the levels above.</param>
    internal static FathomTargetResilience ToResilience(SnmpReach reach)
        => new(ToBreaker(reach.Breaker), reach.Deadline, reach.InFlight, reach.Rate) { Pipelines = reach.Resilience ?? [] };

    /// <summary>A row as the target it describes, with the reach words as the tree settled them and the defaults where nothing spoke.</summary>
    /// <param name="key">The row's key: its name, and its address when it states none.</param>
    /// <param name="options">The row.</param>
    /// <param name="users">The USM users the security section declares, for a row that names one.</param>
    /// <param name="reach">The reach words, the row's over the levels above; the row alone when <see langword="null"/>.</param>
    internal static SnmpTarget ToTarget(string key, SnmpTargetOptions options, IReadOnlyDictionary<string, UsmUser>? users = null, SnmpReach? reach = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        reach ??= SnmpReach.Of(options);

        return new SnmpTarget
        {
            Name = options.NameOr(key),
            EndPoint = SnmpAddress.Parse(options.AddressOr(key), reach.Port ?? 161),
            Version = reach.Version ?? (reach.User is not null ? SnmpVersion.V3 : SnmpVersion.V2c),
            Tags = options.Tags.ToImmutableDictionary(static pair => pair.Key, static pair => pair.Value ?? string.Empty, StringComparer.Ordinal),

            // Sealed on the way in: the string exists for the length of this expression and never lands in a
            // field, a log, or a record's ToString.
            //
            // And checked on the way in. RequirePlain refuses a value that is still an `enc.v1.` token at the
            // moment a runtime object is built -- the one place that knows no credential could read it. Its
            // own comment claimed it "runs on every path that builds runtime objects"; it had no caller at
            // all, so the ciphertext went on the wire as though it were the community (C5).
            Community = FathomSecrets.RequirePlain(reach.Community, $"{options.NameOr(key)}:Community") ?? "public",
            Timeout = reach.Timeout ?? TimeSpan.FromSeconds(5),
            Retries = reach.Retries ?? 2,
            MaxRepetitions = reach.MaxRepetitions ?? SnmpChannel.BulkRepetitions,

            // Named, not inlined: a credential belongs in one place, and several targets sharing an
            // operator account should share one row rather than repeating a passphrase per device.
            User = reach.User is { } named
                ? users?.GetValueOrDefault(named)
                  ?? throw new InvalidOperationException(
                      $"target '{options.Name ?? options.Address}' names USM user '{named}', which no security section declares")
                : null,
        };
    }

    /// <summary>
    /// What a level contributes to a plan passing through it, or <see langword="null"/> when it says nothing.
    /// Null is the point: a level that configures nothing must contribute nothing, not a fresh set of
    /// defaults that would overwrite what its parent decided.
    /// </summary>
    private static FathomPollOverrides? Overrides(TimeSpan? interval, TimeSpan? stagger)
        => interval is null && stagger is null ? null : new FathomPollOverrides(interval, stagger);
}
