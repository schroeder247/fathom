// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using System.Diagnostics.CodeAnalysis;
using System.Linq.Dynamic.Core;
using System.Linq.Dynamic.Core.Exceptions;
using System.Linq.Expressions;
using System.Net;
using Fathom.Snmp;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Fathom;

/// <summary>What a policy does to the targets its condition selects — the effects Azure Policy gives a rule, in SNMP vocabulary.</summary>
public enum FathomPolicyEffect
{
    /// <summary>Change words on the target: its credential, its version, its wire words, its cadence. What <see cref="FathomPolicyOptions.Set"/> states.</summary>
    Modify,

    /// <summary>Add to the target: labels, watches, branches. What <see cref="FathomPolicyOptions.Add"/> states.</summary>
    Append,

    /// <summary>Do not compose it: the device is not polled while the policy is in force and its condition holds.</summary>
    Deny,

    /// <summary>Say that it matched, at <see cref="FathomPolicyOptions.Log"/>'s level, and change nothing.</summary>
    Audit,
}

/// <summary>
/// <b>A policy: if the device is this, then this must hold — enforced over whatever its row said.</b> A
/// definition, declared once by name; in force wherever it is <i>assigned</i> (<c>Policies: [v3-for-core]</c>
/// on an environment, a scope, a target or a variable), and nowhere else: one assigned nowhere is refused as unused. Where it is in force,
/// a target its <see cref="When"/> selects takes its <see cref="Effect"/>.
/// </summary>
/// <remarks>
/// <para>
/// <b>The third layer, strictly above the other two.</b> The tree gives the reach defaults, nearest wins; a
/// watch gives the ask, its own cadence winning; a policy enforces over both. Several in force at one target
/// apply root-first, so the one assigned nearest the device speaks last — "a scope policy overrides". A node
/// beneath an assignment may <c>Exempt</c> itself.
/// </para>
/// <para>
/// The condition is over the target — its name, its address, its labels, what it said about itself — in the
/// same grammar a watch's <c>Where</c> is written in. Written as text in a file, or as a lambda in code.
/// </para>
/// </remarks>
[OptionsSection("policies", FathomOptionsCardinality.Named, Order = 30)]
public sealed class FathomPolicyOptions : IFathomNamedOptions
{
    /// <summary>
    /// Which devices, as a predicate over the target — <c>Tag("role") == "core"</c>,
    /// <c>Name.StartsWith("edge-")</c>, <c>ResolvedEndPoint.Port == 161</c>. Every device when unset.
    /// Compiled when the configuration is read, so a typo is a startup failure naming the policy.
    /// </summary>
    public string? When { get; set; }

    // The condition handed over as CODE (.When(t => ...)): what a file spells as When. ANDed with it, so the two
    // spellings compose the way two conditions do rather than one silently winning.
    internal Func<SnmpTarget, bool>? Condition { get; set; }

    /// <summary>
    /// <b>Which samples, for a policy that reacts to what a device reports.</b> A predicate over a sample, in the
    /// plane's grammar — <c>Object.Name == "hrStorageUsed.1" &amp;&amp; Value > 90</c>. The policy is
    /// in force at a device from the sample that matches until a later sample of the same object does not
    /// (and <see cref="Holds"/> has passed); <see cref="When"/> still says which devices it may react at. The
    /// effect of an observed policy is one the plane can apply live: a cadence, a watch, a denial, an audit.
    /// </summary>
    public string? Observed { get; set; }

    // The same, handed over as CODE (.Observing(s => ...)). ANDed with the text.
    internal Func<SnmpVariableSample, bool>? ObservedCondition { get; set; }

    /// <summary>
    /// How long an observed policy stays in force after its last matching sample — the hysteresis that stops a
    /// device flapping across a threshold from re-pacing itself every tick. Zero when unset: released by the
    /// next sample of the object that does not match.
    /// </summary>
    public TimeSpan? Holds { get; set; }

    /// <summary>What happens to a device the condition selects; <see cref="FathomPolicyEffect.Modify"/> by default.</summary>
    public FathomPolicyEffect Effect { get; set; } = FathomPolicyEffect.Modify;

    /// <summary>What <see cref="FathomPolicyEffect.Modify"/> states.</summary>
    [ValidateObjectMembers]
    public FathomPolicySetOptions? Set { get; set; }

    /// <summary>What <see cref="FathomPolicyEffect.Append"/> adds.</summary>
    [ValidateObjectMembers]
    public FathomPolicyAddOptions? Add { get; set; }

    /// <summary>What <see cref="FathomPolicyEffect.Audit"/> says.</summary>
    public FathomPolicyLogOptions? Log { get; set; }
}

/// <summary>
/// <b>What a policy modifies.</b> Every word here is a word the tree cascades, spelled the same way; stated
/// here it is enforced over whatever the tree settled. A word left unset states nothing.
/// </summary>
public sealed class FathomPolicySetOptions : ISnmpReachWords
{
    /// <inheritdoc/>
    [Secret]
    public string? Community { get; set; }

    /// <inheritdoc/>
    public SnmpVersion? Version { get; set; }

    /// <inheritdoc/>
    public string? User { get; set; }

    /// <inheritdoc/>
    public IList<string> Resilience { get; } = [];

    /// <inheritdoc/>
    public TimeSpan? Timeout { get; set; }

    /// <inheritdoc/>
    [Range(0, 16)]
    public int? Retries { get; set; }

    /// <inheritdoc/>
    [Range(1, int.MaxValue)]
    public int? MaxRepetitions { get; set; }

    /// <inheritdoc/>
    [ValidateObjectMembers]
    public FathomBreakerOptions? Breaker { get; set; }

    /// <inheritdoc/>
    public TimeSpan? Deadline { get; set; }

    /// <inheritdoc/>
    [Range(1, int.MaxValue)]
    public int? InFlight { get; set; }

    /// <inheritdoc/>
    [Range(0.001, 1_000_000)]
    public double? Rate { get; set; }

    /// <summary>How often the selected devices poll — over the watch's own cadence, because this is enforcement.</summary>
    public TimeSpan? Interval { get; set; }

    /// <summary>How wide to spread their first ticks.</summary>
    public TimeSpan? Stagger { get; set; }
}

/// <summary>What a policy appends to the devices it selects.</summary>
public sealed class FathomPolicyAddOptions
{
    /// <summary>Labels, added to whatever the device carries; a key stated again takes the new value.</summary>
    public IDictionary<string, string> Tags { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>What the device polls, added to the variables the tree gave it — "a Cisco device also polls <c>cpmCPUTotal5minRev</c>".</summary>
    public IList<SnmpVariableOptions> Variables { get; } = [];
}

/// <summary>What an auditing policy says when a device matches.</summary>
public sealed class FathomPolicyLogOptions
{
    /// <summary>At what level.</summary>
    public LogLevel Level { get; set; } = LogLevel.Information;

    /// <summary>What to say; the policy's and the device's names ride along as properties.</summary>
    public string Message { get; set; } = string.Empty;
}

/// <summary>One policy, read: its condition compiled, its user found, its words settled.</summary>
internal sealed record FathomPolicy(
    string Name,
    Func<SnmpTarget, bool> Condition,
    Func<SnmpVariableSample, bool>? Observed,
    TimeSpan Holds,
    FathomPolicyEffect Effect,
    SnmpReach Set,
    ProtectedSecret? Community,
    UsmUser? User,
    FathomPollOverrides? Cadence,
    IReadOnlyDictionary<string, string> Tags,
    IReadOnlyList<SnmpVariableOptions> Variables,
    LogLevel Level,
    string Message)
{
    /// <summary>Whether this policy selects <paramref name="target"/>.</summary>
    public bool Selects(SnmpTarget target) => FathomPolicies.Judged(Condition, target);
}

/// <summary>What the policies in force at one device made of it.</summary>
/// <param name="Target">The device as they leave it.</param>
/// <param name="Resilience">The resilience words as the policies leave them.</param>
/// <param name="Cadence">The cadence they enforce, or <see langword="null"/> for none.</param>
/// <param name="Variables">The variables they appended.</param>
/// <param name="Denied">Whether one of them denies the device — it is not composed.</param>
/// <param name="Applied">The policies that selected it, in the order they applied; part of what identifies the node.</param>
/// <param name="Armed">The observed policies in force at it whose condition holds: applied by the plane, sample by sample.</param>
/// <param name="SetBy">
/// What each applied policy said, by the word it said it in — <c>Timeout</c>, <c>Interval</c>, <c>Tags:lldp</c>,
/// <c>Variables:ifTable</c> — to <c>policy &lt;name&gt;</c>, the last one to say it: the provenance of the enforcement.
/// </param>
internal sealed record FathomShaping(
    SnmpTarget Target,
    FathomTargetResilience Resilience,
    FathomPollOverrides? Cadence,
    IReadOnlyList<SnmpVariableOptions> Variables,
    bool Denied,
    IReadOnlyList<string> Applied,
    IReadOnlyList<FathomPolicy> Armed,
    IReadOnlyDictionary<string, string> SetBy);

/// <summary>
/// <b>Policies, read and applied.</b> The one place a policy meets a target, so the composed tree and
/// <see cref="FathomConfiguration.Declared(FathomConfiguration, IFathomSecretProtector)"/> cannot disagree about what a configuration says.
/// </summary>
public static class FathomPolicies
{
    // A predicate is text in a configuration, and a configuration is read far more often than it is written: once per
    // composition, and a composition happens on every reload. Compiled once per expression and kept, keyed by
    // the text itself, which is what makes text on this path affordable.
    private static readonly ConcurrentDictionary<string, Func<SnmpTarget, bool>> Predicates = new(StringComparer.Ordinal);

    /// <summary>
    /// The configuration's policies, read: everything a policy needs is settled here — the condition compiled, the
    /// named user found, the effect's payload present — so a configuration that cannot mean anything fails once, at
    /// composition, naming the policy, rather than per target or not at all.
    /// </summary>
    /// <param name="configuration">The graph.</param>
    /// <param name="users">The USM users the security section declares, for a policy that names one.</param>
    /// <param name="secrets">What reads the community a policy sets.</param>
    /// <exception cref="InvalidOperationException">A policy's condition, user or payload cannot be read; the message names the policy.</exception>
    [RequiresDynamicCode("A policy's When is compiled from text at run time, which Native AOT cannot compile ahead of time. A configuration with no When compiles nothing.")]
    [RequiresUnreferencedCode("A policy's When binds members of SnmpTarget by name, which a trimmer cannot see.")]
    internal static IReadOnlyDictionary<string, FathomPolicy> Compile(
        FathomConfiguration configuration, IReadOnlyDictionary<string, UsmUser> users, FathomSecretReader secrets)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var compiled = new Dictionary<string, FathomPolicy>(StringComparer.OrdinalIgnoreCase);
        foreach ((string name, FathomPolicyOptions policy) in configuration.Policies) compiled[name] = Compile(name, policy, users, secrets);
        return compiled;
    }

    [RequiresDynamicCode("A policy's When is compiled from text at run time.")]
    [RequiresUnreferencedCode("A policy's When binds members of SnmpTarget by name.")]
    private static FathomPolicy Compile(string name, FathomPolicyOptions policy, IReadOnlyDictionary<string, UsmUser> users, FathomSecretReader secrets)
    {
        string here = $"Fathom:Policies:{name}";
        Func<SnmpTarget, bool>? condition = policy.When is { Length: > 0 } text ? Predicate(text, here) : null;
        if (policy.Condition is { } code) condition = condition is null ? code : Both(condition, code);
        condition ??= static _ => true;

        FathomPolicySetOptions set = policy.Set ?? new FathomPolicySetOptions();
        UsmUser? user = set.User is { Length: > 0 } named
            ? users.TryGetValue(named, out UsmUser? found)
                ? found
                : throw new InvalidOperationException($"{here}:Set:User: names USM user '{named}', which no security section declares")
            : null;

        if (set.MaxRepetitions is { } page and < 1)
            throw new InvalidOperationException($"{here}:Set:MaxRepetitions must be at least 1, not {page}; a page of nothing walks nowhere");

        // Saying both, and disagreeing, is a configuration that cannot mean anything. Guessing which half was meant
        // would be worse than refusing it.
        if (user is not null && set.Version is { } stated && stated != SnmpVersion.V3)
            throw new InvalidOperationException(
                $"{here}:Set: names USM user '{set.User}', which means v3, but Version says {stated}; one of the two is wrong");

        // What the plane can apply live is the cadence, a variable, a denial, an audit. A credential or a wire word
        // is the channel's, settled when the device was composed; an observed policy that states one would be
        // a promise the plane cannot keep, so it is refused where it is.
        Func<SnmpVariableSample, bool>? observed = null;
        if (policy.Observed is { Length: > 0 } sampled)
        {
            try { observed = FathomPredicates.Compile(sampled); }
            catch (ArgumentException failed) { throw new InvalidOperationException($"{here}:Observed: '{sampled}' is not a predicate over a sample: {failed.Message}", failed); }
        }

        if (policy.ObservedCondition is { } observing) observed = observed is null ? observing : (sample => observed(sample) && observing(sample));
        if (observed is not null)
        {
            if (policy.Effect is FathomPolicyEffect.Modify && (set.Community is not null || set.Version is not null || set.User is not null
                || set.Timeout is not null || set.Retries is not null || set.MaxRepetitions is not null || set.Breaker is not null || set.Deadline is not null || set.InFlight is not null || set.Rate is not null || set.Resilience.Count > 0))
                throw new InvalidOperationException($"{here}: an observed policy may modify the cadence only (Interval, Stagger); a credential or a wire word is settled when the device is composed");
            if (policy.Effect is FathomPolicyEffect.Append && policy.Add is { Tags.Count: > 0 })
                throw new InvalidOperationException($"{here}: an observed policy may append variables only; a label is settled when the device is composed");
            if (policy.Holds is { } holds && holds < TimeSpan.Zero)
                throw new InvalidOperationException($"{here}:Holds: {holds} is not a duration; it must be zero or positive");
            // A denied device is not polled, so no sample of it can lift the denial: only time can.
            if (policy.Effect is FathomPolicyEffect.Deny && policy.Holds is not { } held || policy.Effect is FathomPolicyEffect.Deny && policy.Holds <= TimeSpan.Zero)
                throw new InvalidOperationException($"{here}:Holds: an observed denial must say how long it holds; a denied device is not polled, so no sample of it can lift the denial");
        }

        // An effect without its payload is a policy that does nothing, and a policy that does nothing is a
        // configuration to fix, not a silence to ship.
        switch (policy.Effect)
        {
            case FathomPolicyEffect.Modify when policy.Set is null:
                throw new InvalidOperationException($"{here}: Effect is Modify but nothing is Set; state the words to enforce, or choose another effect");
            case FathomPolicyEffect.Append when policy.Add is null || (policy.Add.Tags.Count == 0 && policy.Add.Variables.Count == 0):
                throw new InvalidOperationException($"{here}: Effect is Append but nothing is under Add; add Tags or Variables");
            case FathomPolicyEffect.Audit when policy.Log is null || string.IsNullOrWhiteSpace(policy.Log.Message):
                throw new InvalidOperationException($"{here}: Effect is Audit but Log has no Message; say what a match means");
            default:
                break;
        }

        return new FathomPolicy(
            name,
            condition,
            observed,
            policy.Holds ?? TimeSpan.Zero,
            policy.Effect,
            SnmpReach.Of(set, $"policy {name}") with { Version = set.Version ?? (user is not null ? SnmpVersion.V3 : null) },
            secrets.Read(set.Community, $"{here}:Set:Community"),
            user,
            set.Interval is null && set.Stagger is null ? null : new FathomPollOverrides(set.Interval, set.Stagger),
            policy.Add?.Tags.ToDictionary(pair => pair.Key, pair => pair.Value ?? string.Empty, StringComparer.Ordinal) ?? new Dictionary<string, string>(StringComparer.Ordinal),
            [.. policy.Add?.Variables ?? []],
            policy.Log?.Level ?? LogLevel.Information,
            policy.Log?.Message ?? string.Empty);
    }

    /// <summary>
    /// <b>The policies in force at one place: the ones assigned on the path to it, and no others.</b> Root first, so
    /// the nearest assignment speaks last: each level's assignments from the environment down. A policy assigned
    /// nowhere is in force nowhere (the configuration refuses it as unused), so nothing reaches a device that the
    /// path to it does not name. An exemption at a level removes the policy for that level and everything beneath.
    /// </summary>
    /// <param name="compiled">Every policy the configuration declares.</param>
    /// <param name="levels">Each level from the environment to the node, its assignments and its exemptions.</param>
    /// <param name="here">Where the node is, for a failure naming an unknown policy.</param>
    /// <exception cref="InvalidOperationException">A level assigns a policy the configuration does not declare.</exception>
    internal static IReadOnlyList<FathomPolicy> InForce(
        IReadOnlyDictionary<string, FathomPolicy> compiled,
        IEnumerable<(IList<string> Policies, IList<string> Exempt, string Here)> levels,
        string here)
    {
        if (compiled.Count == 0) return [];

        var exempt = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ordered = new List<FathomPolicy>();

        foreach ((IList<string> policies, IList<string> exemptions, string level) in levels)
        {
            foreach (string name in exemptions)
            {
                if (!compiled.ContainsKey(name)) throw new InvalidOperationException($"{level}:Exempt: names policy '{name}', which the configuration does not declare");
                exempt.Add(name);
            }

            foreach (string name in policies)
            {
                if (!compiled.TryGetValue(name, out FathomPolicy? policy)) throw new InvalidOperationException($"{level}:Policies: names policy '{name}', which the configuration does not declare");
                ordered.Add(policy);
            }
        }

        _ = here;
        return exempt.Count == 0 ? ordered : [.. ordered.Where(policy => !exempt.Contains(policy.Name))];
    }

    /// <summary>Every policy name assigned at any node of the configuration: a declared policy missing from it is in force nowhere.</summary>
    /// <param name="configuration">The graph.</param>
    internal static IReadOnlySet<string> Assigned(FathomConfiguration configuration)
    {
        var assigned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (FathomEnvironmentOptions environment in configuration.Environments.Values) Walk(environment, assigned);
        return assigned;

        static void Walk(IFathomScopeWords level, HashSet<string> assigned)
        {
            assigned.UnionWith(level.Policies);
            foreach (SnmpVariableOptions variable in level.Variables) assigned.UnionWith(variable.Policies);
            foreach (SnmpTargetOptions target in level.Targets.Values)
            {
                assigned.UnionWith(target.Policies);
                foreach (SnmpVariableOptions variable in target.Variables) assigned.UnionWith(variable.Policies);
            }

            foreach (FathomScopeOptions scope in level.Scopes.Values) Walk(scope, assigned);
        }
    }

    /// <summary>The target as the policies in force leave it: each in turn, the ones that select it taking their effect.</summary>
    /// <param name="inForce">The policies in force at the device, root first.</param>
    /// <param name="target">The target the tree settled.</param>
    /// <param name="resilience">The resilience words the tree settled for it.</param>
    /// <param name="audit">Where an auditing policy says a device matched; silent when <see langword="null"/>.</param>
    internal static FathomShaping Apply(IReadOnlyList<FathomPolicy> inForce, SnmpTarget target, FathomTargetResilience resilience, ILogger? audit = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (inForce.Count == 0) return new FathomShaping(target, resilience, null, [], false, [], [], new Dictionary<string, string>(StringComparer.Ordinal));

        FathomPollOverrides? cadence = null;
        List<SnmpVariableOptions> variables = [];
        List<string> applied = [];
        List<FathomPolicy> armed = [];
        var setBy = new Dictionary<string, string>(StringComparer.Ordinal);
        bool denied = false;

        foreach (FathomPolicy policy in inForce)
        {
            if (!policy.Selects(target)) continue;
            // An observed policy is armed here and applied by the plane, sample by sample (FathomTargetNode.Observed).
            if (policy.Observed is not null)
            {
                armed.Add(policy);
                continue;
            }

            applied.Add(policy.Name);
            switch (policy.Effect)
            {
                case FathomPolicyEffect.Modify:
                    (target, resilience) = Modified(target, resilience, policy);
                    if (policy.Cadence is { } enforced) cadence = Over(cadence, enforced);
                    foreach ((string word, string origin) in policy.Set.Origins) setBy[word] = origin;
                    if (policy.User is not null) setBy[nameof(SnmpTarget.User)] = $"policy {policy.Name}";
                    if (policy.Cadence?.Interval is not null) setBy[nameof(FathomPollOverrides.Interval)] = $"policy {policy.Name}";
                    if (policy.Cadence?.Stagger is not null) setBy[nameof(FathomPollOverrides.Stagger)] = $"policy {policy.Name}";
                    break;
                case FathomPolicyEffect.Append:
                    if (policy.Tags.Count > 0) target = target with { Tags = target.Tags.SetItems(policy.Tags) };
                    variables.AddRange(policy.Variables);
                    foreach (string tag in policy.Tags.Keys) setBy[$"Tags:{tag}"] = $"policy {policy.Name}";
                    foreach (string @object in policy.Variables.SelectMany(variable => variable.Objects)) setBy[$"Variables:{@object}"] = $"policy {policy.Name}";
                    break;
                case FathomPolicyEffect.Deny:
                    denied = true;
                    break;
                case FathomPolicyEffect.Audit:
                    if (audit is not null) FathomLog.PolicyMatched(audit, policy.Level, policy.Name, target.Name, policy.Message);
                    break;
                default:
                    break;
            }
        }

        return new FathomShaping(target, resilience, cadence, variables, denied, applied, armed, setBy);
    }

    /// <summary>The cadence the policies assigned to one branch enforce on it, and whether one denies it.</summary>
    /// <param name="inForce">The policies assigned to the branch, root first.</param>
    /// <param name="target">The device the branch is on, as the tree and its policies settled it.</param>
    internal static (FathomPollOverrides? Cadence, bool Denied, string? IntervalBy) ApplyToBranch(IReadOnlyList<FathomPolicy> inForce, SnmpTarget target)
    {
        FathomPollOverrides? cadence = null;
        bool denied = false;
        string? intervalBy = null;
        foreach (FathomPolicy policy in inForce)
        {
            if (policy.Observed is not null || !policy.Selects(target)) continue;
            if (policy.Effect is FathomPolicyEffect.Deny) denied = true;
            if (policy.Effect is FathomPolicyEffect.Modify && policy.Cadence is { } enforced)
            {
                cadence = Over(cadence, enforced);
                if (enforced.Interval is not null) intervalBy = $"policy {policy.Name}";
            }
        }

        return (cadence, denied, intervalBy);
    }

    /// <summary>A later policy's cadence over an earlier one's: the later word where it has one.</summary>
    private static FathomPollOverrides Over(FathomPollOverrides? earlier, FathomPollOverrides later)
        => earlier is null ? later : new FathomPollOverrides(later.Interval ?? earlier.Interval, later.Stagger ?? earlier.Stagger);

    private static (SnmpTarget, FathomTargetResilience) Modified(SnmpTarget target, FathomTargetResilience resilience, FathomPolicy policy)
    {
        SnmpReach set = policy.Set;
        return (target with
        {
            Community = policy.Community ?? target.Community,
            Version = set.Version ?? target.Version,
            User = policy.User ?? target.User,
            Timeout = set.Timeout ?? target.Timeout,
            Retries = set.Retries ?? target.Retries,
            MaxRepetitions = set.MaxRepetitions ?? target.MaxRepetitions,
        }, resilience with
        {
            Breaker = FathomSettlement.ToBreaker(set.Breaker) ?? resilience.Breaker,
            Deadline = set.Deadline ?? resilience.Deadline,
            InFlight = set.InFlight ?? resilience.InFlight,
            Rate = set.Rate ?? resilience.Rate,
            Pipelines = set.Resilience ?? resilience.Pipelines,
        });
    }

    /// <summary>Two conditions read as one, which is what stating both has always meant.</summary>
    private static Func<SnmpTarget, bool> Both(Func<SnmpTarget, bool> first, Func<SnmpTarget, bool> second)
        => target => first(target) && second(target);

    /// <summary>
    /// Whether a condition selects a target, where a target with no address yet cannot be judged by one that
    /// needs an address, and is not selected. A name has an address only once something resolves it, the tree
    /// composes from what is known at the time, and listing a configuration's targets resolves nothing at all; so
    /// <c>ResolvedEndPoint.Port == 161</c> must be a condition that does not hold yet, never one that brings the
    /// composition down.
    /// </summary>
    internal static bool Judged(Func<SnmpTarget, bool> condition, SnmpTarget target)
    {
        if (target.Resolved is null && target.EndPoint is not IPEndPoint)
        {
            try { return condition(target); }
            catch (InvalidOperationException) { return false; }                            // it asked for the address there is not
        }

        return condition(target);
    }

    /// <summary>A predicate over a target, compiled from text, kept for as long as the text is in use.</summary>
    /// <param name="predicate">The expression.</param>
    /// <param name="here">The configuration key the expression sits at, for the failure.</param>
    /// <exception cref="InvalidOperationException">The expression is not a predicate over a target; the message names the key and quotes it.</exception>
    // The grammar's members, kept through trimming: Dynamic LINQ finds them by reflection, and a member the trimmer took
    // reads as a type name it cannot find ("Type 'Object.Name' not found") only in a native binary (beta PERF-001).
    [DynamicDependency(FathomPredicates.Grammar, typeof(SnmpVariableSample))]
    [DynamicDependency(FathomPredicates.Grammar, typeof(SnmpObjectReference))]
    [DynamicDependency(FathomPredicates.Grammar, typeof(SnmpValue))]
    [DynamicDependency(FathomPredicates.Grammar, typeof(MibNode))]
    [DynamicDependency(FathomPredicates.Grammar, typeof(Oid))]
    [DynamicDependency(FathomPredicates.Grammar, typeof(SmiType))]
    [DynamicDependency(FathomPredicates.Grammar, typeof(SnmpTarget))]
    [DynamicDependency(FathomPredicates.Grammar, typeof(string))]
    // Dynamic LINQ types its operators by reflecting over interfaces of its own; a trimmed binary had lost them, and refused
    // '&&' between two Booleans.
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicMethods, "System.Linq.Dynamic.Core.Parser.SupportedOperands.IAddSignatures", "System.Linq.Dynamic.Core")]
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicMethods, "System.Linq.Dynamic.Core.Parser.SupportedOperands.IArithmeticSignatures", "System.Linq.Dynamic.Core")]
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicMethods, "System.Linq.Dynamic.Core.Parser.SupportedOperands.IEqualitySignatures", "System.Linq.Dynamic.Core")]
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicMethods, "System.Linq.Dynamic.Core.Parser.SupportedOperands.ILogicalSignatures", "System.Linq.Dynamic.Core")]
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicMethods, "System.Linq.Dynamic.Core.Parser.SupportedOperands.INegationSignatures", "System.Linq.Dynamic.Core")]
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicMethods, "System.Linq.Dynamic.Core.Parser.SupportedOperands.INotSignatures", "System.Linq.Dynamic.Core")]
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicMethods, "System.Linq.Dynamic.Core.Parser.SupportedOperands.IRelationalSignatures", "System.Linq.Dynamic.Core")]
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicMethods, "System.Linq.Dynamic.Core.Parser.SupportedOperands.IShiftSignatures", "System.Linq.Dynamic.Core")]
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicMethods, "System.Linq.Dynamic.Core.Parser.SupportedOperands.ISubtractSignatures", "System.Linq.Dynamic.Core")]
    [RequiresDynamicCode("Dynamic LINQ compiles the expression tree it parses.")]
    [RequiresUnreferencedCode("Dynamic LINQ binds members by name.")]
    public static Func<SnmpTarget, bool> Predicate(string predicate, string here = "a policy")
    {
        ArgumentNullException.ThrowIfNull(predicate);
        if (Predicates.TryGetValue(predicate, out Func<SnmpTarget, bool>? known)) return known;

        try
        {
            FathomPredicates.Bounded(predicate, nameof(predicate));
        }
        catch (ArgumentException unbounded)
        {
            throw new InvalidOperationException($"{here}:When is not a predicate over a target: {unbounded.Message}", unbounded);
        }

        try
        {
            LambdaExpression lambda = DynamicExpressionParser.ParseLambda<SnmpTarget, bool>(
                FathomPredicates.Config, createParameterCtor: false, predicate);
            Func<SnmpTarget, bool> compiled = ((Expression<Func<SnmpTarget, bool>>)lambda).Compile();
            return Predicates.GetOrAdd(predicate, compiled);
        }
        catch (ParseException failed)
        {
            // Not cached: a failure is a configuration to fix, and the next read should say so again. A lookup on the tag
            // map is refused by the parser whatever is admitted (FathomPredicates.Config), so the message names the word.
            string word = predicate.Contains("Tags", StringComparison.Ordinal) ? "; read a tag with Tag(\"name\"), which is null when the target has none" : string.Empty;
            throw new InvalidOperationException($"{here}:When: '{predicate}' is not a predicate over a target: {failed.Message}{word}", failed);
        }
    }
}
