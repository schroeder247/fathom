// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Text.Json;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using static Fathom.FathomSettlement;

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
/// (<see cref="FathomConfiguration.Declared(FathomConfiguration, IFathomSecretProtector)"/>), the channel factory and the validator all walk
/// the graph through the hosting layer's settlement: the reach words cascade, the policies in force apply, and a target
/// declared twice in one address space is composed once. The tree hands that walk what to make of each level — a
/// scope, an environment, a node per settled device — and there is no second walk to disagree with the first.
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
    /// <param name="metrics">Where the tree's polls measure themselves; the package's own meter when <see langword="null"/>.</param>
    /// <param name="corpus">The corpus as it stands when the tree composes again; <paramref name="mib"/> for good when <see langword="null"/>.</param>
    /// <param name="resolve">How a named target gets its address — discovery's answer, as it stands; a name stays unresolved when <see langword="null"/>.</param>
    /// <param name="identities">
    /// Where a USM user named by a device is found when the configuration does not declare it — a directory, a
    /// keyring, systemd credentials. The configuration's own declaration wins on a name they both hold: it is the
    /// nearer of the two, as everything nearer wins here.
    /// </param>
    /// <param name="secrets">What opens an <c>enc.v1.</c> secret; without one, a configuration that holds one is refused.</param>
    public static FathomEnvironments Compose(
        FathomConfiguration options,
        SnmpMib mib,
        Func<SnmpTarget, FathomTargetResilience, string, ISnmpQueryable> channels,
        TimeProvider? clock = null,
        ILoggerFactory? loggers = null,
        IConfiguration? configuration = null,
        Func<string, IReadOnlyList<System.Net.EndPoint>>? discovered = null,
        FathomEnvironmentMetrics? metrics = null,
        Func<SnmpMib>? corpus = null,
        Func<SnmpTarget, SnmpTarget>? resolve = null,
        Func<IReadOnlyDictionary<string, UsmUser>>? identities = null,
        IFathomSecretProtector? secrets = null)
        => Compose(FathomSecretReader.Over(secrets), options, mib, channels, clock, loggers, configuration, discovered, metrics, corpus, resolve, identities);

    // The container's own reader, so a token it has opened is not opened again for the tree.
    internal static FathomEnvironments Compose(
        FathomSecretReader secrets,
        FathomConfiguration options,
        SnmpMib mib,
        Func<SnmpTarget, FathomTargetResilience, string, ISnmpQueryable> channels,
        TimeProvider? clock,
        ILoggerFactory? loggers,
        IConfiguration? configuration,
        Func<string, IReadOnlyList<System.Net.EndPoint>>? discovered,
        FathomEnvironmentMetrics? metrics,
        Func<SnmpMib>? corpus,
        Func<SnmpTarget, SnmpTarget>? resolve,
        Func<IReadOnlyDictionary<string, UsmUser>>? identities)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(mib);
        ArgumentNullException.ThrowIfNull(channels);

        configuration ??= new ConfigurationBuilder().Build();
        metrics ??= new FathomEnvironmentMetrics();
        Func<string, IReadOnlyList<System.Net.EndPoint>> given = discovered ?? (static _ => []);
        // What the root learned by exploring -- the neighbours of a seed -- answers a Discover before the
        // resolver does; the root does not exist until the first assembly, so the lookup reaches it lazily.
        FathomEnvironments? built = null;
        IReadOnlyList<System.Net.EndPoint> Lookup(string service) => built?.Learned(service) is { } learned ? learned : given(service);
        SnmpAssembly first = Assemble(options, mib, channels, clock, loggers, configuration, Lookup, metrics, resolve, previous: null, secrets, identities);
        var root = new FathomEnvironments(first.Environments, mib, configuration)
        {
            Log = loggers?.CreateLogger(FathomLogKind.Category(FathomLogKind.Polls, null)) ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance,
            LastOptions = options,
            Metrics = metrics,
        };
        built = root;
        root.Discovered = Lookup;
        // Composition is reconciliation: the same walk, handed what stands so it can keep what did not change
        // -- over the corpus as it stands now, so a node whose names changed is composed afresh.
        root.Recomposer = next => Assemble(next, corpus?.Invoke() ?? mib, channels, clock, loggers, configuration, Lookup, metrics, resolve, root, secrets, identities);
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
        FathomEnvironmentMetrics metrics,
        Func<SnmpTarget, SnmpTarget>? resolve,
        FathomEnvironments? previous,
        FathomSecretReader secrets,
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

        Composing context = Composing.Of(options, mib, configuration, discovered, resolve, loggers, secrets, identities) with
        {
            Identify = previous is null ? static (_, _) => null : previous.Identity,
        };
        // One word for the whole tree, read by every poll beneath it, the ones kept from the composition before included.
        metrics.PerDevice = options.Telemetry?.PerDevice ?? false;
        var building = new Building(channels, clock, loggers, metrics)
        {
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

                // Opened by the one reader of secrets, when a target, a user or a policy refers to one.
                FathomConfigurationSection.Secrets => AlreadyFolded,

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
                FathomConfigurationSection.Environments => () => environments = Walk<IFathomNode, FathomEnvironment>(
                    options,
                    context,
                    (settled, composing) => Target(settled, composing, building),
                    (name, children, overrides, section) => FathomScope.Of(name, children, overrides, mib, section),
                    (name, children, overrides, section) => new FathomEnvironment(children, overrides, mib, name, section)),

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

        return new SnmpAssembly(environments, building.Reused, mib);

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

    /// <summary>What the tree needs beyond the walk to make a node of a settled device, and what it kept from the walk before.</summary>
    private sealed record Building(
        Func<SnmpTarget, FathomTargetResilience, string, ISnmpQueryable> Channels,
        TimeProvider? Clock,
        ILoggerFactory? Loggers,
        FathomEnvironmentMetrics Metrics)
    {
        public Dictionary<string, Stack<FathomTargetNode>>? Reusable { get; init; }
        public HashSet<FathomTargetNode> Reused { get; } = [];
    }

    /// <summary>The node one settled device becomes — kept from the previous composition when nothing about it changed.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "every branch becomes a child of the node, which disposes its children")]
    private static FathomTargetNode? Target(SnmpSettled settled, Composing context, Building building)
    {
        SnmpTarget target = settled.Shaped.Target;
        string path = Path(settled.Parent, target.Name);

        // The same words at the same place, under the same users and policies, the same watches in force, are
        // the same node -- kept as it is, its polls untouched. Anything else composes afresh. The node keeps the
        // words' SHA-256, never the words: they hold its community, and through the version every user's
        // passphrase, and a node lives as long as the tree does. A digest is all an equality needs.
        string key = Digest($"{path}|{JsonSerializer.Serialize(settled.Row, FathomConfigurationJson.Default.SnmpTargetOptions)}"
            + $"|{JsonSerializer.Serialize((IList<SnmpVariableOptions>)[.. settled.Inherited.Select(one => one.Variable), .. settled.Shaped.Variables], FathomConfigurationJson.Default.IListSnmpVariableOptions)}"
            + $"|{Describe(settled.Reach)}|{Secrets(target)}|{context.Version}|mib{Identity(context.Mib)}|at{target.Resolved}"
            + $"|policies:{string.Join(',', settled.Shaped.Applied)}|armed:{string.Join(',', settled.Shaped.Armed.Select(policy => policy.Name))}"
            + $"|{settled.Shaped.Cadence}|id:{target.Identity}");
        if (building.Reusable is { } reusable && reusable.TryGetValue(key, out Stack<FathomTargetNode>? same) && same.TryPop(out FathomTargetNode? kept))
        {
            building.Reused.Add(kept);
            return kept;
        }

        SnmpMib mib = context.Mib;
        TimeProvider? clock = building.Clock;

        // One channel for the target, shared by every variable beneath it -- which is what lets a target's
        // branches batch into one PDU rather than one datagram each. Named by its path, environment first, so
        // the factory can mint it over the environment's own sockets when it has them.
        ISnmpQueryable reached = building.Channels(target, settled.Shaped.Resilience, path);
        ISnmpQueryable channel = reached;
        // Its reads are logged where it is built, under its own path, so instrumentation arrives by composition.
        if (building.Loggers is { } loggers)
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
            building.Loggers,
            path,
            settled.Section,
            building.Metrics)
        { CompositionKey = key, Wire = reached as ISnmpChannel, LeaveOpen = true, Resilience = settled.Shaped.Resilience };      // the root's, which closes its channel
        node.Composed(FathomPull.Settle(polled.Select(entry => entry.Declared.Variable), mib), settled.Shaped.Cadence, settled.Shaped.Armed,
            InForce(settled, polled));
        return node;
    }

    /// <summary>
    /// The secrets the device is spoken to with, told apart: a reference reads the same when what is in its store changes,
    /// and only the devices that use the one that did are other nodes.
    /// </summary>
    private static string Secrets(SnmpTarget target)
        => target.User is { } user
            ? $"{target.Community.Fingerprint}/{user.AuthPassword.Fingerprint}/{user.AuthKey.Fingerprint}/{user.PrivPassword.Fingerprint}/{user.PrivKey.Fingerprint}"
            : target.Community.Fingerprint;

    /// <summary>The reach words as text, for the key that decides whether a node is the one composed before.</summary>
    private static string Describe(SnmpReach reach)
        => $"{reach.Community}|{reach.Version}|{reach.User}|{reach.Port}|{reach.Timeout}|{reach.Retries}|{reach.MaxRepetitions}|{reach.Deadline}|{reach.InFlight}|{reach.Rate}|{reach.ResilienceText}"
           + (reach.Breaker is { } b ? $"|{b.FailureRatio}/{b.MinimumThroughput}/{b.SamplingDuration}/{b.BreakDuration}" : "|");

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
}
