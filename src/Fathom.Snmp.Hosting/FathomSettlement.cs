// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Immutable;
using System.Text.Json;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Fathom;

/// <summary>
/// <b>The graph, settled.</b> The one walk that turns a <see cref="FathomConfiguration"/>'s rows into devices: the
/// reach words cascade (<see cref="SnmpReach"/>), the policies in force apply (<see cref="FathomPolicies"/>), what each
/// device pulls is decided, and a target declared twice in one address space — the same name on the same conversation —
/// is settled once.
/// </summary>
/// <remarks>
/// Everything that asks "which devices, spoken to how" reads this walk: the channel factory minting a declared target
/// by name, the list of a configuration's targets (<see cref="FathomConfiguration.Declared(FathomConfiguration, IFathomSecretProtector)"/>), the
/// validator, and the tree, which hands the walk what to make of each level. There is no second walk to disagree with
/// the first, and nothing here builds a node: the tree is the layer above.
/// </remarks>
internal static class FathomSettlement
{
    /// <summary>What every level of the walk needs, and what the walk accumulates.</summary>
    internal sealed record Composing(
        SnmpMib Mib,
        IConfiguration Configuration,
        IReadOnlyDictionary<string, UsmUser> Users,
        IReadOnlyDictionary<string, FathomPolicy> Policies,
        string Version,
        Func<string, IReadOnlyList<System.Net.EndPoint>> Discovered,
        Func<SnmpTarget, SnmpTarget> Resolve,
        ILogger? Audit,
        FathomSecretReader Secrets)
    {
        /// <summary>What the device at a path said it is, when the root has asked it; <see langword="null"/> until then.</summary>
        public Func<string, SnmpDeviceIdentity?> Identify { get; init; } = static _ => null;

        /// <summary>The targets composed so far, by identity: one name on one conversation in one address space is composed once.</summary>
        public HashSet<SnmpIdentity> Composed { get; } = [];

        /// <summary>The conversations composed so far, whatever they were named: a row that names nothing joins one of these.</summary>
        public HashSet<SnmpIdentity> Conversations { get; } = [];

        [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("AOT", "IL3050", Justification = FathomPredicates.TextRunsUnderAot)]
        [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2026", Justification = FathomPredicates.GrammarIsKept)]
        public static Composing Of(
            FathomConfiguration options,
            SnmpMib mib,
            IConfiguration configuration,
            Func<string, IReadOnlyList<System.Net.EndPoint>>? discovered,
            Func<SnmpTarget, SnmpTarget>? resolve,
            ILoggerFactory? loggers,
            FathomSecretReader secrets,
            Func<IReadOnlyDictionary<string, UsmUser>>? identities = null)
        {
            secrets = secrets.For(options);
            IReadOnlyDictionary<string, UsmUser> users = FathomSettlement.Users(options.Security, secrets, identities);
            return new Composing(
                mib,
                configuration,
                users,
                FathomPolicies.Compile(options, users, secrets),
                FathomSettlement.Version(options),
                discovered ?? (static _ => []),
                resolve ?? (static target => target),
                loggers?.CreateLogger(FathomLogKind.Category(FathomLogKind.Rules, null)),
                secrets);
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
    /// <c>Configuration</c> points where an operator would go to change it.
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

        /// <summary>The networks that Discover may find devices in, when it names any.</summary>
        public IList<string> DiscoveryNetworks { get; init; } = [];

        /// <summary>What it pulls and at what cadence (<see cref="FathomSettlement.Pulls(FathomSettlement.Composing, SnmpSettled, SnmpTarget)"/>), when the read-back asked; empty in the tree's own walk.</summary>
        public IReadOnlyList<Pulled> Pulls { get; init; } = [];
    }

    /// <summary>
    /// The walk: every environment, its scopes and its rows, each row settled — reach cascaded, policies
    /// applied, identity checked — and handed to <paramref name="leaf"/>, which makes of it what the caller wants: a
    /// node for the tree, a listing for the configuration. A level is handed to <paramref name="scope"/> and
    /// <paramref name="environment"/> with what was made beneath it, its cadence words and its live section.
    /// </summary>
    /// <typeparam name="TNode">What a row or a scope becomes.</typeparam>
    /// <typeparam name="TEnvironment">What an environment becomes.</typeparam>
    internal static IReadOnlyList<TEnvironment> Walk<TNode, TEnvironment>(
        FathomConfiguration options,
        Composing context,
        Func<SnmpSettled, Composing, TNode?> leaf,
        Func<string, IReadOnlyList<TNode>, FathomPollOverrides?, IConfiguration, TNode> scope,
        Func<string, IReadOnlyList<TNode>, FathomPollOverrides?, IConfiguration, TEnvironment> environment)
        where TNode : class
    {
        // A graph written without the container -- by hand, then composed -- folds its top-level targets here.
        FathomConfiguration.Fold(options);
        List<TEnvironment> environments = [];
        foreach ((string key, FathomEnvironmentOptions declared) in options.Environments)
        {
            string name = declared.Name ?? key;
            string here = $"Fathom:Environments:{key}";
            IConfiguration section = context.Configuration.GetSection(ConfigurationPath.Combine("Environments", key));
            ImmutableList<Level> levels = [new Level(declared.Policies, declared.Exempt, here, declared.Interval, declared.Stagger, $"environment {name}")];
            List<TNode> children = Children(declared, [], name, key, name, here, section, SnmpReach.Of(declared, $"environment {name}"), Branches([], declared.Variables, section, here), levels, context, leaf, scope);
            environments.Add(environment(name, children, Overrides(declared.Interval, declared.Stagger), section));
        }

        return environments;
    }

    /// <summary>A walk that makes nothing of a level: the listings read the rows alone.</summary>
    internal static object Nothing(string name, IReadOnlyList<object> children, FathomPollOverrides? overrides, IConfiguration section) => children;

    /// <summary>The scopes, rows and discovered rows beneath one level, each settled with the words the level cascades.</summary>
    private static List<TNode> Children<TNode>(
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
        Func<SnmpSettled, Composing, TNode?> leaf,
        Func<string, IReadOnlyList<TNode>, FathomPollOverrides?, IConfiguration, TNode> scope)
        where TNode : class
    {
        List<TNode> children = [];

        foreach ((string key, FathomScopeOptions declared, IConfiguration scopeSection, string scopeHere, IReadOnlyList<ScopeKey> below) in Arrange(level.Scopes, carried, section, here))
        {
            string name = declared.Name ?? key;
            string origin = $"scope {Path(path, name).Replace('.', '/')}";
            children.Add(scope(
                name,
                Children(
                    declared, below, environment, environmentKey, Path(path, name), scopeHere, scopeSection,
                    SnmpReach.Of(declared, origin).Over(reach),
                    Branches(variables, declared.Variables, scopeSection, scopeHere),
                    levels.Add(new Level(declared.Policies, declared.Exempt, scopeHere, declared.Interval, declared.Stagger, origin)),
                    context, leaf, scope),
                Overrides(declared.Interval, declared.Stagger),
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
                    && leaf(settled with { Discovery = discover.Service, DiscoveryNetworks = discover.Networks }, context) is { } node)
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
        SnmpTarget settled = context.Resolve(ToTarget(key, row, context.Secrets, context.Users, reach));
        // What the device said it is, once asked: a fact a policy may select on (Implements, Vendor, Model),
        // carried on the target like a label, and part of what makes the node the node.
        if (context.Identify(Path(parent, settled.Name)) is { } known) settled = settled with { Identity = known };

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
    /// <param name="secrets">What reads the graph's secrets.</param>
    internal static IEnumerable<(SnmpTarget Target, FathomTargetResilience Resilience)> Targets(FathomConfiguration options, FathomSecretReader secrets)
    {
        List<(SnmpTarget, FathomTargetResilience)> targets = [];
        Composing context = Composing.Of(options, SnmpMib.Default, new ConfigurationBuilder().Build(), null, null, null, secrets);
        Walk<object, object>(options, context, (settled, _) =>
        {
            targets.Add((settled.Shaped.Target, settled.Shaped.Resilience));
            return null;
        }, Nothing, Nothing);
        return targets;
    }

    /// <summary>
    /// <b>Whether the tree could follow a configuration, asked before it is taken</b>: the tree's own walk, with every
    /// object its devices pull resolved, and nothing built. What binds can still name a USM user nobody declares or an
    /// object no MIB has, and only the walk finds that. A <c>Discover</c> is settled for one stand-in address, so its
    /// words are read without asking the network.
    /// </summary>
    /// <param name="options">The graph.</param>
    /// <param name="mib">The corpus the graph would be composed over.</param>
    /// <param name="secrets">What reads the graph's secrets.</param>
    /// <param name="identities">Where a USM user the configuration does not declare is found.</param>
    /// <exception cref="InvalidOperationException">The tree could not follow it; the message names what and where.</exception>
    internal static void Check(FathomConfiguration options, SnmpMib mib, FathomSecretReader secrets, Func<IReadOnlyDictionary<string, UsmUser>>? identities)
    {
        Composing context = Composing.Of(options, mib, new ConfigurationBuilder().Build(), static _ => StandIn, null, null, secrets, identities);
        Walk<object, object>(options, context, (settled, composing) =>
        {
            foreach (Pulled pulled in Pulls(composing, settled, settled.Shaped.Target))
                foreach (string named in pulled.Declared.Variable.Objects)
                {
                    try { _ = mib.Resolve(SnmpObjectReference.FromString(named)); }
                    catch (Exception unknown) when (unknown is SnmpUnknownObjectException or ArgumentException or FormatException)
                    {
                        throw new InvalidOperationException($"{pulled.Declared.Here}: '{named}' for target '{settled.Shaped.Target.Name}': {unknown.Message}", unknown);
                    }
                }

            return null;
        }, Nothing, Nothing);
    }

    // An address of TEST-NET-1 (RFC 5737), which no device has.
    private static readonly System.Net.EndPoint[] StandIn = [new System.Net.IPEndPoint(new System.Net.IPAddress([192, 0, 2, 1]), 161)];

    /// <summary>
    /// Every target a graph declares, settled exactly as the tree settles them, with what settled it — the reach
    /// words' origins, the policies' provenance, why each watch is in force — and the path it sits at.
    /// </summary>
    /// <param name="options">The graph.</param>
    /// <param name="mib">How names resolve.</param>
    /// <param name="secrets">What reads the graph's secrets.</param>
    /// <param name="discovered">
    /// What each Discover answers now -- the running tree's own lookup (<c>FathomEnvironments.Discovered</c>) --
    /// so the targets a sweep, a service or an exploration found are settled beside the declared ones.
    /// </param>
    internal static IReadOnlyList<(string Path, SnmpSettled Settled)> Settled(FathomConfiguration options, SnmpMib mib, FathomSecretReader secrets, Func<string, IReadOnlyList<System.Net.EndPoint>>? discovered = null)
    {
        List<(string, SnmpSettled)> settled = [];
        Composing context = Composing.Of(options, mib, new ConfigurationBuilder().Build(), discovered, null, null, secrets);
        Walk<object, object>(options, context, (one, composing) =>
        {
            one = one with { Pulls = Pulls(composing, one, one.Shaped.Target) };
            // The tree's separators become slashes, never the dots in a name (an address, a host name): 10.0.0.1 stays itself.
            settled.Add((one.Parent.Length == 0 ? one.Shaped.Target.Name : $"{one.Parent.Replace('.', '/')}/{one.Shaped.Target.Name}", one));
            return null;
        }, Nothing, Nothing);
        return settled;
    }

    // What every target's composition depends on beyond its own words: the users it may name and the policies
    // that shape every target whatever its row says. Change any and no target is the node it was. As a
    // digest, computed once a composition, so every target's key carries sixty-four characters of it rather than
    // the sections themselves -- the Security section's passphrases included.
    internal static string Version(FathomConfiguration options)
        => Digest(JsonSerializer.Serialize(options.Security, FathomConfigurationJson.Default.SnmpSecurityOptions)
           + JsonSerializer.Serialize(options.Policies, FathomConfigurationJson.Default.IDictionaryStringFathomPolicyOptions)
           + options.Policies.Values.Count(policy => policy.Condition is not null)
           + options.Policies.Values.Count(policy => policy.ObservedCondition is not null)
           + JsonSerializer.Serialize(options.Resilience, FathomConfiguration.DataOf<IDictionary<string, FathomResilienceOptions>>())
           + options.Resilience.Values.Count(resilience => resilience.Strategies is not null));

    internal static string Digest(string words) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(words)));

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
    internal static FathomBreaker? ToBreaker(FathomBreakerOptions? options)
        => options is null ? null : new FathomBreaker(options.FailureRatio, options.MinimumThroughput, options.SamplingDuration, options.BreakDuration);

    /// <summary>The tree's own path, dotted: what names a node's log categories.</summary>
    internal static string Path(string parent, string name) => $"{parent}.{name}";

    // ── the pull, and the watches ──────────────────────────────────────────────────────────────────

    /// <summary>Whether anything is polled: a variable declared on some level of some environment, or one a policy appends.</summary>
    /// <param name="options">The configuration.</param>
    internal static bool Pulls(FathomConfiguration options)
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

    // ── the users, and a row as a target ───────────────────────────────────────────────────────────

    /// <summary>The USM users a security section declares, by name, each localized once.</summary>
    /// <param name="security">The section; none when <see langword="null"/>.</param>
    /// <param name="secrets">What reads their passphrases and keys.</param>
    /// <param name="identities">Where a name the configuration does not declare is looked for; the configuration wins on a name in both.</param>
    internal static IReadOnlyDictionary<string, UsmUser> Users(SnmpSecurityOptions? security, FathomSecretReader secrets, Func<IReadOnlyDictionary<string, UsmUser>>? identities = null)
    {
        IReadOnlyDictionary<string, UsmUser> declared = Documented(security, secrets);
        if (identities?.Invoke() is not { Count: > 0 } elsewhere) return declared;

        // The configuration is the nearer of the two: a user it declares is the one used, and the store answers
        // for every name it does not -- which is how a passphrase lives in a directory and never in a plan.
        var users = new Dictionary<string, UsmUser>(declared, StringComparer.Ordinal);
        foreach ((string name, UsmUser user) in elsewhere) users.TryAdd(name, user);
        return users;
    }


    private static Dictionary<string, UsmUser> Documented(SnmpSecurityOptions? security, FathomSecretReader secrets)
        // A dictionary, so a name meaning two different users is refused where the key is added rather than
        // by a check somebody has to remember to write.
        => (security?.Users ?? []).ToDictionary(user => user.Name, user => User(user, $"USM user '{user.Name}'", secrets), StringComparer.Ordinal);

    /// <summary>One user as declared, its passphrases and keys read, checked by <see cref="UsmUser"/>'s own rule.</summary>
    /// <param name="user">The row.</param>
    /// <param name="here">Where it is, for a refusal.</param>
    /// <param name="secrets">What reads its secrets.</param>
    internal static UsmUser User(SnmpUserOptions user, string here, FathomSecretReader secrets)
    {
        var declared = new UsmUser
        {
            UserName = user.Name,
            Auth = user.Auth,
            Priv = user.Priv,
            // A key outright where the configuration gives one, the passphrase it came from otherwise -- read whatever the
            // protocol says, so one with no protocol to use it is refused rather than dropped (Validate).
            AuthKey = Word(user.AuthKey, nameof(user.AuthKey)),
            AuthPassword = user.AuthKey is not { Length: > 0 } ? Word(user.AuthPassword, nameof(user.AuthPassword)) : default,
            PrivKey = Word(user.PrivKey, nameof(user.PrivKey)),
            PrivPassword = user.PrivKey is not { Length: > 0 } ? Word(user.PrivPassword, nameof(user.PrivPassword)) : default,
        };
        // A key still sealed in its token is not hex yet, so a user is checked where its secrets are open.
        if (!secrets.Leaves(user.AuthKey, user.AuthPassword, user.PrivKey, user.PrivPassword)) declared.Validate(nameof(user));
        return declared;

        ProtectedSecret Word(string? word, string name) => secrets.Read(word, $"{here}:{name}") ?? default;
    }

    /// <summary>The resilience words the tree settled for a row: its breaker, deadline, limits and named pipelines.</summary>
    /// <param name="reach">The reach words, the row's over the levels above.</param>
    internal static FathomTargetResilience ToResilience(SnmpReach reach)
        => new(ToBreaker(reach.Breaker), reach.Deadline, reach.InFlight, reach.Rate) { Pipelines = reach.Resilience ?? [] };

    /// <summary>A row as the target it describes, with the reach words as the tree settled them and the defaults where nothing spoke.</summary>
    /// <param name="key">The row's key: its name, and its address when it states none.</param>
    /// <param name="options">The row.</param>
    /// <param name="secrets">What reads its community.</param>
    /// <param name="users">The USM users the security section declares, for a row that names one.</param>
    /// <param name="reach">The reach words, the row's over the levels above; the row alone when <see langword="null"/>.</param>
    internal static SnmpTarget ToTarget(string key, SnmpTargetOptions options, FathomSecretReader secrets, IReadOnlyDictionary<string, UsmUser>? users = null, SnmpReach? reach = null)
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
            // A token is opened and a reference read here, or refused, so neither's text ever goes on the wire as though it were the community (C5).
            Community = secrets.Read(reach.Community, $"target '{options.NameOr(key)}': its Community") ?? "public",
            Timeout = reach.Timeout ?? TimeSpan.FromSeconds(5),
            Retries = reach.Retries ?? 2,
            MaxRepetitions = reach.MaxRepetitions ?? SnmpChannel.BulkRepetitions,

            // Named, not inlined: a credential belongs in one place, and several targets sharing an
            // operator account should share one row rather than repeating a passphrase per device.
            User = reach.User is { } named
                ? users?.GetValueOrDefault(named)
                  ?? throw new InvalidOperationException(
                      // Who said the word, as the read-back names it, and the target by its name (beta CFG-012: the address was
                      // named, and the target blamed for a word its environment said).
                      $"the {(reach.Origins.GetValueOrDefault(nameof(SnmpReach.User)) is { } said && said != SnmpReach.Row ? said : $"target row '{options.NameOr(key)}'")} "
                      + $"names USM user '{named}' for target '{options.NameOr(key)}', and no entry under Fathom:Security:Users declares it")
                : null,
        };
    }

    /// <summary>
    /// What a level contributes to a plan passing through it, or <see langword="null"/> when it says nothing.
    /// Null is the point: a level that configures nothing must contribute nothing, not a fresh set of
    /// defaults that would overwrite what its parent decided.
    /// </summary>
    internal static FathomPollOverrides? Overrides(TimeSpan? interval, TimeSpan? stagger)
        => interval is null && stagger is null ? null : new FathomPollOverrides(interval, stagger);
}
