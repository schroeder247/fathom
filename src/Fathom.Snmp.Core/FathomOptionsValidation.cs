// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Text;
using Fathom.Snmp;
using Microsoft.Extensions.Options;

namespace Fathom;

/// <summary>
/// Validates the graph at startup, so a bad key is a failure that names <b>where</b> it is rather than a
/// device that mysteriously never answers.
/// </summary>
/// <remarks>
/// <para>
/// The walk is written rather than generated, and for a reason the compiler stated: scopes nest inside
/// scopes, and the framework's <c>[OptionsValidator]</c> refuses a circular type reference because it emits
/// a static walk. A recursive graph needs a recursive walk — but the leaves it visits are validated by the
/// generator from their own annotations (<c>SnmpOptionsValidators.cs</c>), so a bound is stated once, on the
/// property, and the walk only says where.
/// </para>
/// <para>
/// It uses no reflection, so the assembly stays trim- and AOT-safe — and it can do something the generated
/// validator could not, which is say <i>which</i> environment, <i>which</i> scope and <i>which</i> row the
/// problem is in.
/// </para>
/// </remarks>
internal sealed class FathomEnvironmentGraphValidator : IValidateOptions<FathomConfiguration>
{
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("AOT", "IL3050", Justification = "compiling a condition written as text is what reading the configuration means; a configuration with none compiles nothing")]
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "the members a condition may name are the target's, listed on SnmpTarget")]
    public ValidateOptionsResult Validate(string? name, FathomConfiguration options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var problems = new List<string>();

        if (options.Exchange is { } exchange) Exchange("Fathom:Exchange", exchange, problems);
        foreach ((string key, FathomEnvironmentOptions environment) in options.Environments)
        {
            string here = $"Fathom:Environments:{key}";
            if (environment.Exchange is { } own) Exchange($"{here}:Exchange", own, problems);
            Level(here, environment, options, problems);

            // One level of grouping: environment, then site, then target. A site is where a target lives --
            // one answer per target, which is what a tree can hold. Anything finer or cross-cutting (rack,
            // role, vendor) is a tag or a policy, because a target cannot sit in two branches
            // (PHILOSOPHY-APPLIED §5.9q: "there should not be scopes inside of scopes").
            foreach ((string siteKey, FathomScopeOptions site) in environment.Scopes)
                foreach (string nested in site.Scopes.Keys)
                    problems.Add(
                        $"{here}:Scopes:{siteKey}:Scopes:{nested}: a scope cannot hold scopes; an environment holds sites and a site holds targets. "
                        + "Group finer than a site with a tag (Tags: { rack: b12 }) or a policy, which select a target wherever it sits.");
        }

        // A file the corpus is read from is a fact about this machine, checked where every other fault is: a
        // module that is not there, or a directory word whose root is not, would otherwise surface as whatever
        // the first read of it threw, wherever that happened (M7).
        if (options.Mibs is { } mibs)
        {
            for (int i = 0; i < mibs.Directories.Count; i++)
                if (mibs.Directories[i] is { Length: > 0 } word && !Directory.Exists(MibDirectoryLoader.Split(word).Root))
                    problems.Add($"Fathom:Mibs:Directories:{i}: '{word}' names no directory ('{Path.GetFullPath(MibDirectoryLoader.Split(word).Root)}' does not exist)");
            for (int i = 0; i < mibs.Modules.Count; i++)
                if (!File.Exists(mibs.Modules[i]))
                    problems.Add($"Fathom:Mibs:Modules:{i}: '{mibs.Modules[i]}' is not a file ('{Path.GetFullPath(mibs.Modules[i])}' does not exist)");
            for (int i = 0; i < mibs.TrustedKeys.Count; i++)
            {
                try { foreach (System.Security.Cryptography.ECDsa key in MibAssemblyStore.TrustedKeys([mibs.TrustedKeys[i]])) key.Dispose(); }
                catch (FormatException bad) { problems.Add($"Fathom:Mibs:TrustedKeys:{i}: {bad.Message}"); }
            }
        }

        // How many cables out an exploration follows: the annotation says 1 to 16, and the graph is where it is read
        // (ValidateDataAnnotations sees only the root's own members, never a section's).
        if (options.Identify is { Hops: < 1 or > 16 } identify)
            problems.Add($"Fathom:Identify:Hops: {identify.Hops} is outside 1 to 16; an exploration follows at least one cable and at most sixteen");

        foreach ((string profileName, SnmpChannelProfileOptions profile) in options.Channels)
        {
            // A profile's channel holds to a target's bounds (Port, Retries, Rate, ...), checked at start as a row's is.
            if (profile.Channel is { } channel) Leaf($"Fathom:Channels:{profileName}:Channel", new SnmpChannelOptionsValidator().Validate(null, channel), problems);
            Breaker($"Fathom:Channels:{profileName}:Channel", profile.Channel?.Breaker, profile.Channel?.Deadline, profile.Channel?.Timeout, problems, ranges: false);
        }
        foreach ((string agentName, SnmpAgentOptions agent) in options.Agents)
        {
            if (agent.Concurrency is { } concurrency and (< 1 or > 4096))
                problems.Add($"Fathom:Agents:{agentName}:Concurrency must be between 1 and 4096, not {concurrency}");
            foreach (string network in agent.Communities.Keys)
                if (!System.Net.IPNetwork.TryParse(network, out _)) problems.Add($"Fathom:Agents:{agentName}:Communities: '{network}' is not a network in CIDR notation");
            foreach (string network in agent.WriteCommunities.Keys)
                if (!System.Net.IPNetwork.TryParse(network, out _)) problems.Add($"Fathom:Agents:{agentName}:WriteCommunities: '{network}' is not a network in CIDR notation");

            // A capture that is not there is a typo in a path, and it should stop a deployment with the path to it
            // rather than leave an agent with nothing to answer from at the first request.
            if (agent.Serves is { Length: > 0 } serves && !File.Exists(serves))
                problems.Add($"Fathom:Agents:{agentName}:Serves: '{serves}' does not exist; it names a recording (.snmprec) or a variable set saved as JSON (SnmpVariableSet.ToJson)");
        }

        // A policy's wire words are a target's, so they hold to a target's bounds: a Set that says 40 retries or no
        // requests in flight is refused where it is written, not discovered on the devices it selects.
        foreach ((string policyName, FathomPolicyOptions policy) in options.Policies)
        {
            if (policy.Set is not { } set) continue;
            string here = $"Fathom:Policies:{policyName}:Set";
            if (set.InFlight is { } inFlight and < 1) problems.Add($"{here}:InFlight must be at least 1, not {inFlight}");
            if (set.MaxRepetitions is { } page and < 1) problems.Add($"{here}:MaxRepetitions must be at least 1, not {page}; a page of nothing walks nowhere");
            if (set.Rate is { } rate and <= 0) problems.Add($"{here}:Rate must be positive, not {rate}");
            if (set.Interval is { } cadence && cadence <= TimeSpan.Zero) problems.Add($"{here}:Interval: {cadence} is not a cadence; it must be positive");
            Ranges(here, set.Retries, set.Rate, problems);
            Breaker(here, set.Breaker, set.Deadline, set.Timeout, problems);
        }

        // Compiled here rather than trusted: a condition that does not parse, a user nothing declares and an
        // effect with no payload are all configuration faults, and a fault is worth exactly as much as the place it
        // names. Compiling is the only way to know, and it is what composition would do a moment later.
        if (options.Policies.Count > 0)
            try { _ = FathomPolicies.Compile(options, FathomEnvironmentComposition.Users(options.Security)); }
            catch (Exception failure) when (failure is InvalidOperationException or ArgumentException)
            {
                problems.Add(failure.Message);
            }

        if (options.Security is { } security)
            for (int i = 0; i < security.Users.Count; i++)
            {
                // The rule is UsmUser's own (RFC 3414 §3.1: no priv without auth, no auth without a passphrase);
                // this only says where in the configuration the user that breaks it is.
                try { _ = FathomEnvironmentComposition.Users(new SnmpSecurityOptions { Users = { security.Users[i] } }); }
                catch (ArgumentException failure) { problems.Add($"Fathom:Security:Users:{i}: {failure.Message}"); }
            }

        foreach ((string watchName, FathomWatchOptions watch) in options.Watches)
        {
            string here = $"Fathom:Watches:{watchName}";
            if (watch.Interval is { } cadence && cadence <= TimeSpan.Zero) problems.Add($"{here}:Interval: {cadence} is not a cadence; it must be positive");
            if (watch.Where is { Length: > 0 } where)
                try { _ = FathomPolicies.Predicate(where, here); }
                catch (InvalidOperationException failure) { problems.Add(failure.Message.Replace(":When:", ":Where:", StringComparison.Ordinal)); }
            for (int i = 0; i < watch.Rules.Count; i++) Rule($"{here}:Rules:{i}", watch.Rules[i], problems);
        }

        foreach ((string sinkName, FathomSinkOptions sink) in options.Sinks)
        {
            string here = $"Fathom:Sinks:{sinkName}";
            if (string.IsNullOrWhiteSpace(sink.Kind)) problems.Add($"{here}: a sink needs a Kind");
            if (sink.Where is { Length: > 0 } where)
            {
                try { FathomPredicates.Compile(where); }
                catch (ArgumentException failure) { problems.Add($"{here}:Where: {failure.Message}"); }
            }
        }

        return problems.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(problems);
    }

    private static void Exchange(string path, SnmpExchangeOptions exchange, List<string> problems)
    {
        Leaf(path, new SnmpExchangeOptionsValidator().Validate(null, exchange), problems);
        if (exchange.Bind is { Length: > 0 } bind && !System.Net.IPAddress.TryParse(bind, out _))
            problems.Add($"{path}:Bind: '{bind}' is not an IP address of this host");
    }

    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("AOT", "IL3050", Justification = "compiling a rule written as text is what validating it means; a configuration without one compiles nothing")]
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "the members a rule may name are the sample's, listed in FathomPredicates")]
    private static void Rule(string here, FathomLogRuleOptions rule, List<string> problems)
    {
        if (string.IsNullOrWhiteSpace(rule.When)) { problems.Add($"{here}: a rule has no When"); return; }
        try { FathomPredicates.Compile(rule.When); }
        catch (ArgumentException failure) { problems.Add($"{here}:When: {failure.Message}"); }
    }

    // The bounds a channel's Retries and Rate carry ([Range] on SnmpChannelOptions), for a level or a policy that says
    // them outside a Channel block, where no generated validator reaches.
    private static void Ranges(string here, int? retries, double? rate, List<string> problems)
    {
        if (retries is { } count and (< 0 or > 16)) problems.Add($"{here}:Retries must be between 0 and 16, not {count}");
        if (rate is { } fast and > 1_000_000) problems.Add($"{here}:Rate must be at most 1000000 a second, not {fast}");
    }

    /// <summary>One level of the tree — an environment or a scope — its own words, its rows, and the levels beneath.</summary>
    private static void Level(string here, IFathomScopeWords level, FathomConfiguration configuration, List<string> problems)
    {
        if (level.InFlight is { } inFlight and < 1) problems.Add($"{here}:InFlight must be at least 1, not {inFlight}");
        if (level.MaxRepetitions is { } page and < 1) problems.Add($"{here}:MaxRepetitions must be at least 1, not {page}; a page of nothing walks nowhere");
        if (level.Rate is { } rate and <= 0) problems.Add($"{here}:Rate must be positive, not {rate}");
        Ranges(here, level.Retries, level.Rate, problems);
        if (level.Interval is { } cadence && cadence <= TimeSpan.Zero) problems.Add($"{here}:Interval: {cadence} is not a cadence; it must be positive");
        if (level.Discover is { Service: { Length: > 0 } service } && System.Net.IPNetwork.TryParse(service, out System.Net.IPNetwork network))
        {
            if (network.BaseAddress.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) problems.Add($"{here}:Discover:Service: only an IPv4 network can be swept");
            else if (network.PrefixLength < SnmpNetworkEndpoints.NarrowestPrefix) problems.Add($"{here}:Discover:Service: a sweep of {service} is wider than /{SnmpNetworkEndpoints.NarrowestPrefix} and is refused");
        }

        // A network named here is checked the way Agents:Communities' are: IPNetwork parses it, or the deployment
        // stops with the path to the typo -- rather than an exploration silently refusing every neighbour it
        // reaches because '10.0.0/8' is not a network.
        foreach (string space in level.Discover?.Networks ?? [])
            if (!System.Net.IPNetwork.TryParse(space, out _))
                problems.Add($"{here}:Discover:Networks: '{space}' is not a network in CIDR notation");

        // A neighbour source is the one source with no extent of its own: a sweep is a prefix, the Services:
        // section is a list somebody wrote, a hostname is one device, but lldp:// follows whatever the devices
        // advertise. So it must say where it may discover into, and saying nothing is refused here rather than at
        // the first pass -- a configuration whose reach nobody can predict should not start. Asking for every
        // address there is stays available, as something a configuration asks for out loud.
        if (level.Discover is { Service: { Length: > 0 } neighbours } discovery
            && neighbours.StartsWith(FathomEnvironments.NeighborScheme, StringComparison.OrdinalIgnoreCase)
            && discovery.Networks.Count == 0)
            problems.Add($"{here}:Discover:Networks: a neighbour source ('{neighbours}') must name the networks it may discover into, in CIDR notation; '0.0.0.0/0' and '::/0' together ask for every address there is, and '0.0.0.0/0' alone leaves out a neighbour that advertises only IPv6");
        Breaker(here, level.Breaker, level.Deadline, level.Timeout, problems);
        if (level.Discover is { } discover) Leaf($"{here}:Discover", new FathomDiscoverOptionsValidator().Validate(null, discover), problems);
        Assigned(here, level.Policies, level.Exempt, level.Watches, configuration, problems);
        for (int i = 0; i < level.Targets.Count; i++) Target($"{here}:Targets:{i}", level.Targets[i], configuration, problems);
        for (int i = 0; i < level.Variables.Count; i++) Variable($"{here}:Variables:{i}", level.Variables[i], configuration, problems);

        foreach ((string key, FathomScopeOptions scope) in level.Scopes) Level($"{here}:Scopes:{key}", scope, configuration, problems);
    }

    // A name assigned here must be a name the configuration declares: an assignment of nothing is a typo, and the
    // policy the operator meant is not in force while it stands.
    private static void Assigned(string here, IList<string> policies, IList<string> exempt, IList<string>? watches, FathomConfiguration configuration, List<string> problems)
    {
        foreach (string policy in policies)
            if (!configuration.Policies.ContainsKey(policy)) problems.Add($"{here}:Policies: names policy '{policy}', which the configuration does not declare");
        foreach (string policy in exempt)
            if (!configuration.Policies.ContainsKey(policy)) problems.Add($"{here}:Exempt: names policy '{policy}', which the configuration does not declare");
        foreach (string watch in watches ?? [])
            if (!configuration.Watches.ContainsKey(watch)) problems.Add($"{here}:Watches: names watch '{watch}', which the configuration does not declare");
    }

    // What a generated leaf validator found, each failure placed where it is in the configuration.
    private static void Leaf(string path, ValidateOptionsResult result, List<string> problems)
    {
        if (result.Failed) problems.AddRange(result.Failures.Select(failure => $"{path}: {failure}"));
    }

    // A breaker's words, wherever they are said: the ranges are its annotations (generated); a window too
    // small to mean anything is a duration rule, and a deadline shorter than one attempt's timeout can never be met.
    private static void Breaker(string path, FathomBreakerOptions? breaker, TimeSpan? deadline, TimeSpan? timeout, List<string> problems, bool ranges = true)
    {
        if (breaker is not null)
        {
            if (ranges) Leaf($"{path}:Breaker", new FathomBreakerOptionsValidator().Validate(null, breaker), problems);
            if (breaker.SamplingDuration <= TimeSpan.Zero) problems.Add($"{path}:Breaker:SamplingDuration must be positive");
            if (breaker.BreakDuration <= TimeSpan.Zero) problems.Add($"{path}:Breaker:BreakDuration must be positive");
        }

        if (deadline is { } bound)
        {
            if (bound <= TimeSpan.Zero) problems.Add($"{path}:Deadline must be positive");
            else if (timeout is { } attempt && bound < attempt) problems.Add($"{path}:Deadline ({bound}) is shorter than one attempt's Timeout ({attempt}), so it can never be met");
        }
    }

    private static void Target(string path, SnmpTargetOptions target, FathomConfiguration configuration, List<string> problems)
    {
        // The row's name in parentheses, never as another segment. `Targets:1:core-1:Watches` reads like a
        // configuration key and is not one -- an operator who greps their configuration for it finds nothing, and
        // the whole point of this validator is to name a place that can be gone to. Parenthesised, the real
        // key (`…:Targets:1`) is still the prefix, and the device is still named.
        string here = target.Name is { Length: > 0 } || target.Address is { Length: > 0 }
            ? $"{path} ({target.Name ?? target.Address})"
            : path;

        if (string.IsNullOrWhiteSpace(target.Address))
        {
            problems.Add($"{path}: a target has no Address");
            return;
        }

        // Parsed here rather than left to fail at the first poll: an unparseable endpoint in a file is a
        // typo, and a typo should stop a deployment starting rather than make one device silently mute.
        try
        {
            _ = SnmpAddress.Parse(target.Address, target.Channel?.Port ?? 161);
        }
        catch (Exception failure) when (failure is FormatException or ArgumentException)
        {
            problems.Add($"{here}: '{target.Address}' is not an address ({failure.Message})");
        }

        // A secret that is still an `enc.v1.` token when the configuration is validated means nothing composed can
        // read it. Reported here, with every other configuration problem, because that is what it is: the
        // alternative was carrying the ciphertext through composition and putting it on the wire as though it
        // were the community string, so a device's rejection read as an authentication failure (C5).
        if (FathomSecretProtector.IsProtected(target.Community))
            problems.Add($"{here}:Community is an encrypted secret (enc.v1.), but no credential was composed to read it "
                + "-- compose AddFathomSecretProtection(...) with the same passphrase the export used");

        // Port, Retries, InFlight and the breaker's ranges are the channel's annotations, generated.
        if (target.Channel is { } channel) Leaf($"{here}:Channel", new SnmpChannelOptionsValidator().Validate(null, channel), problems);
        Breaker($"{here}:Channel", target.Channel?.Breaker, target.Channel?.Deadline, target.Channel?.Timeout, problems, ranges: false);

        // The row says the wire words as every level does (M6). Their ranges are the channel's annotations, so
        // the row's words are checked as the channel block they mean; the deadline rule sees both places.
        var row = new SnmpChannelOptions { Timeout = target.Timeout, Retries = target.Retries, MaxRepetitions = target.MaxRepetitions, Breaker = target.Breaker, Deadline = target.Deadline, InFlight = target.InFlight, Rate = target.Rate };
        Leaf(here, new SnmpChannelOptionsValidator().Validate(null, row), problems);
        Breaker(here, target.Breaker, target.Deadline ?? target.Channel?.Deadline, target.Timeout ?? target.Channel?.Timeout, problems, ranges: false);

        // One word, one place: a row and its Channel are the same level, so a word said in both has no nearer
        // one to win, and the configuration is asked to say it once.
        if (target.Channel is { } said)
            foreach ((string word, bool both) in (ReadOnlySpan<(string, bool)>)[
                (nameof(ISnmpWireWords.Timeout), target.Timeout is not null && said.Timeout is not null),
                (nameof(ISnmpWireWords.Retries), target.Retries is not null && said.Retries is not null),
                (nameof(ISnmpWireWords.MaxRepetitions), target.MaxRepetitions is not null && said.MaxRepetitions is not null),
                (nameof(ISnmpWireWords.Breaker), target.Breaker is not null && said.Breaker is not null),
                (nameof(ISnmpWireWords.Deadline), target.Deadline is not null && said.Deadline is not null),
                (nameof(ISnmpWireWords.InFlight), target.InFlight is not null && said.InFlight is not null),
                (nameof(ISnmpWireWords.Rate), target.Rate is not null && said.Rate is not null)])
                if (both) problems.Add($"{here}:{word} is also said at {here}:Channel:{word}; a target says a wire word once, on the row or in its Channel");
        if (target.Interval is { } cadence && cadence <= TimeSpan.Zero) problems.Add($"{here}:Interval: {cadence} is not a cadence; it must be positive");
        Assigned(here, target.Policies, target.Exempt, target.Watches, configuration, problems);

        for (int i = 0; i < target.Variables.Count; i++) Variable($"{here}:Variables:{i}", target.Variables[i], configuration, problems);
    }

    private static void Variable(string path, SnmpVariableOptions variable, FathomConfiguration configuration, List<string> problems)
    {
        if (string.IsNullOrWhiteSpace(variable.OidPrefix))
            problems.Add($"{path}: a variable has no OidPrefix");
        if (variable.Interval is { } cadence && cadence <= TimeSpan.Zero) problems.Add($"{path}:Interval: {cadence} is not a cadence; it must be positive");
        Assigned(path, variable.Policies, variable.Exempt, null, configuration, problems);
    }

    /// <summary>Every problem on one line, for a message a person reads once and acts on.</summary>
    internal static string Describe(IEnumerable<string> problems)
    {
        var text = new StringBuilder("the Fathom configuration is not usable:");
        foreach (string problem in problems) text.Append("\n  • ").Append(problem);
        return text.ToString();
    }
}
