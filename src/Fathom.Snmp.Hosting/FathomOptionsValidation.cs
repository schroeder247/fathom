// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Text;
using Fathom.Snmp;
using Microsoft.Extensions.Options;
using Polly;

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
/// <param name="secrets">What reads the graph's secrets: the container's, so a token nothing can open is a fault like any other, or none where no container exists yet.</param>
internal sealed class FathomEnvironmentGraphValidator(FathomSecretReader secrets) : IValidateOptions<FathomConfig>
{
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("AOT", "IL3050", Justification = FathomPredicates.TextRunsUnderAot)]
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2026", Justification = FathomPredicates.GrammarIsKept)]
    public ValidateOptionsResult Validate(string? name, FathomConfig options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var problems = new List<string>();

        // The stores, then every secret: each store asked once for all the config refers to in it, and each word
        // that cannot be read reported here with every other fault, because that is what it is. Carried on, a token's
        // or a reference's text would go on the wire as though it were the community, and the device's rejection
        // would read as an authentication failure (C5).
        FathomSecretReader reader = secrets.For(options);
        foreach ((string store, FathomSecretStoreOptions declared) in options.Secrets) Store($"Fathom:Secrets:{store}", declared, reader, problems);
        (string Key, string Word)[] words = [.. FathomSecretWords.In(options)];
        reader.Gather(words.Select(static said => said.Word));
        foreach ((string key, string word) in words)
        {
            try { _ = reader.Read(word, key); }
            catch (InvalidOperationException unread) { problems.Add(unread.Message); }
        }

        if (options.Exchange is { } exchange) Exchange("Fathom:Exchange", exchange, problems);
        Pipelines(options, problems);
        foreach ((string named, FathomPolicyOptions policy) in options.Policies)
            if (policy.Set is { } set)
            {
                Leaf($"Fathom:Policies:{named}:Set", new FathomPolicySetOptionsValidator().Validate(null, set), problems);
                Resilience($"Fathom:Policies:{named}:Set", set.Resilience, options, problems);
            }
        foreach ((string key, FathomEnvironmentOptions environment) in options.Environments)
        {
            string here = $"Fathom:Environments:{key}";
            if (environment.Exchange is { } own) Exchange($"{here}:Exchange", own, problems);
            Level(here, environment, options, problems);

            // A scope is named by its path, so one path is one scope: written twice -- as east/rack-3 and as rack-3
            // inside east -- it would be two rows for one level, and which spoke last would be an accident of order.
            Dictionary<string, string> paths = new(StringComparer.OrdinalIgnoreCase);
            ScopePaths(here, string.Empty, environment.Scopes, paths, problems);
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
        }

        // How many cables out an exploration follows: the annotation says 1 to 16, and the graph is where it is read
        // (the root has no generated validator of its own: this walk is what visits each section).
        if (options.Identify is { Hops: < 1 or > 16 } identify)
            problems.Add($"Fathom:Identify:Hops: {identify.Hops} is outside 1 to 16; an exploration follows at least one cable and at most sixteen");

        foreach ((string receiverName, SnmpReceiverOptions receiver) in options.Receivers)
            Leaf($"Fathom:Receivers:{receiverName}", new SnmpReceiverOptionsValidator().Validate(null, receiver), problems);

        foreach ((string agentName, SnmpAgentOptions agent) in options.Agents)
        {
            Leaf($"Fathom:Agents:{agentName}", new SnmpAgentOptionsValidator().Validate(null, agent), problems);
            foreach (string network in agent.Communities.Keys)
                if (!System.Net.IPNetwork.TryParse(network, out _)) problems.Add($"Fathom:Agents:{agentName}:Communities: '{network}' is not a network in CIDR notation");
            foreach (string network in agent.WriteCommunities.Keys)
                if (!System.Net.IPNetwork.TryParse(network, out _)) problems.Add($"Fathom:Agents:{agentName}:WriteCommunities: '{network}' is not a network in CIDR notation");

            // A write granted to a user nobody declares is granted to nobody, and the user who was meant is refused (beta PSB-012).
            foreach (string user in agent.WriteUsers)
                if (options.Security?.Users.Any(declared => string.Equals(declared.Name, user, StringComparison.Ordinal)) is not true)
                    problems.Add($"Fathom:Agents:{agentName}:WriteUsers: names user '{user}', which Security:Users does not declare");

            // A capture that is not there is a typo in a path, and it should stop a deployment with the path to it
            // rather than leave an agent with nothing to answer from at the first request.
            if (agent.Serves is { Length: > 0 } serves && !File.Exists(serves))
                problems.Add($"Fathom:Agents:{agentName}:Serves: '{serves}' does not exist; it names a recording (.snmprec, as Export-SnmpRecording writes one) or a variable set saved as JSON (SnmpVariableSet.ToJson)");
        }

        // Compiled here rather than trusted: a condition that does not parse, a user nothing declares and an
        // effect with no payload are all config faults, and a fault is worth exactly as much as the place it
        // names. Compiling is the only way to know, and it is what composition would do a moment later.
        FathomSecretReader unopened = FathomSecretReader.Unopened.For(options);
        if (options.Policies.Count > 0)
            // The users only have to exist here, and the secrets were read above; what is wrong with either is said where it is.
            try { _ = FathomPolicies.Compile(options, FathomSettlement.Users(options.Security, unopened), unopened); }
            catch (Exception failure) when (failure is InvalidOperationException or ArgumentException)
            {
                problems.Add(failure.Message);
            }

        if (options.Security is { } security)
            for (int i = 0; i < security.Users.Count; i++)
            {
                Leaf($"Fathom:Security:Users:{i}", new SnmpUserOptionsValidator().Validate(null, security.Users[i]), problems);

                // The rule is UsmUser's own (RFC 3414 §3.1: no priv without auth, no auth without a passphrase);
                // this only says where in the config the user that breaks it is.
                try { _ = FathomSettlement.User(security.Users[i], $"Fathom:Security:Users:{i}", reader); }
                catch (InvalidOperationException) { }                                        // a secret of it cannot be read: said above
                catch (ArgumentException failure) { problems.Add($"Fathom:Security:Users:{i}: {failure.Message}"); }
            }

        foreach ((string watchName, FathomWatchOptions watch) in options.Watches)
        {
            string here = $"Fathom:Watches:{watchName}";
            if (watch.Where is { Length: > 0 } where)
            {
                try { FathomPredicates.Compile(where); }
                catch (ArgumentException failure) { problems.Add($"{here}:Where: {failure.Message}"); }
            }

            foreach (string sink in watch.Sinks)
                if (!options.Sinks.ContainsKey(sink)) problems.Add($"{here}:Sinks: names sink '{sink}', which the config does not declare");
            for (int i = 0; i < watch.Rules.Count; i++) Rule($"{here}:Rules:{i}", watch.Rules[i], problems);
        }

        foreach ((string sinkName, FathomSinkOptions sink) in options.Sinks)
        {
            string here = $"Fathom:Sinks:{sinkName}";
            if (string.IsNullOrWhiteSpace(sink.Kind)) problems.Add($"{here}: a sink needs a Kind");
            // Said here, by its key: left to the channel it sizes, the refusal named neither the sink nor the word (beta PSB-017).
            if (sink.Buffer is { } buffer and < 1) problems.Add($"{here}:Buffer must be at least 1, not {buffer}");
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

    // A store says where it is, never how to sign in, so a setting that is a reference is a credential in the file by
    // another road. What the kind makes of its settings is said when it is opened, by the first secret read from it.
    private static void Store(string here, FathomSecretStoreOptions store, FathomSecretReader reader, List<string> problems)
    {
        Leaf(here, new FathomSecretStoreOptionsValidator().Validate(null, store), problems);
        if (reader.Fault(store) is { } fault) problems.Add($"{here}:Kind: {fault}");
        foreach ((string setting, string value) in store.Settings)
            if (FathomSecretReference.Is(value))
                problems.Add($"{here}:Settings:{setting}: a store's settings cannot refer to a secret; it signs in with the machine's identity or its environment");
        if (store.Refresh is { } cadence && cadence <= TimeSpan.Zero) problems.Add($"{here}:Refresh: {cadence} is not a cadence; it must be positive");
        if (store.Allow.Any(string.IsNullOrWhiteSpace)) problems.Add($"{here}:Allow: an empty pattern allows nothing; remove it");
    }

    private static void Exchange(string path, SnmpExchangeOptions exchange, List<string> problems)
    {
        Leaf(path, new SnmpExchangeOptionsValidator().Validate(null, exchange), problems);
        if (exchange.Bind is { Length: > 0 } bind && !System.Net.IPAddress.TryParse(bind, out _))
            problems.Add($"{path}:Bind: '{bind}' is not an IP address of this host");
    }

    /// <summary>
    /// <b>A target name declared at more than one place in one environment</b>, said as a warning whenever the tree is
    /// composed (event 1039): a lookup by the name (<c>Targets["rtr-1"]</c>,
    /// <c>--target rtr-1</c>) cannot tell which is meant and refuses, listing the paths; and where both rows reach the
    /// same device it is polled once, at the first, so the later row's words and tags are not used (beta CFG-005, CFG-017).
    /// </summary>
    internal static IEnumerable<string> Doubled(FathomConfig options)
    {
        foreach ((string key, FathomEnvironmentOptions environment) in options.Environments)
        {
            var named = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            Collect(environment, environment.Name ?? key, named);
            foreach ((string name, List<string> paths) in named.Where(pair => pair.Value.Count > 1).OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
                yield return $"Fathom:Environments:{key}: the target name '{name}' is declared at {string.Join(" and ", paths)}; a lookup by "
                    + $"that name cannot tell which is meant, so ask by path. Where the rows reach the same device it is polled once, at {paths[0]}, "
                    + "and the other rows' words and tags are not used; give each its own name";
        }

        static void Collect(IFathomScopeWords level, string path, Dictionary<string, List<string>> named)
        {
            foreach ((string key, SnmpTargetOptions row) in level.Targets)
            {
                if (row.Anonymous(key)) continue;
                string name = row.NameOr(key);
                if (!named.TryGetValue(name, out List<string>? paths)) named[name] = paths = [];
                paths.Add($"{path}/{name}");
            }

            foreach ((string key, FathomScopeOptions scope) in level.Scopes)
                Collect(scope, $"{path}/{scope.Name ?? key}", named);
        }
    }

    /// <summary>
    /// The definitions nothing names: a policy no level assigns and a sink no watch feeds. Each is in force nowhere --
    /// a library entry kept for later, or a file written when an unassigned definition was in force everywhere -- so it
    /// is said, as a warning, whenever the tree is composed, and never refused: a central library assigned elsewhere is
    /// a config, not a mistake.
    /// </summary>
    internal static IEnumerable<string> Unused(FathomConfig options)
    {
        IReadOnlySet<string> assigned = FathomPolicies.Assigned(options);
        foreach (string policy in options.Policies.Keys.Order(StringComparer.Ordinal))
            if (!assigned.Contains(policy))
                yield return $"Fathom:Policies:{policy}: is assigned nowhere, so it is in force nowhere; name it under Policies: on the environment, scope, target or variable it is for";

        foreach (string sink in options.Sinks.Keys.Order(StringComparer.Ordinal))
            if (!options.Watches.Values.Any(watch => watch.Sinks.Contains(sink, StringComparer.OrdinalIgnoreCase)))
                yield return $"Fathom:Sinks:{sink}: no watch feeds it, so it receives nothing; name it under Sinks: on the watch whose samples it is for";
    }

    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("AOT", "IL3050", Justification = FathomPredicates.TextRunsUnderAot)]
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2026", Justification = FathomPredicates.GrammarIsKept)]
    private static void Rule(string here, FathomLogRuleOptions rule, List<string> problems)
    {
        if (rule.For is { } held && held < TimeSpan.Zero) problems.Add($"{here}:For: {held} is not a wait; it must not be negative");
        if (rule.Repeat is { } again && again < TimeSpan.Zero) problems.Add($"{here}:Repeat: {again} is not a cadence; it must not be negative");
        if (string.IsNullOrWhiteSpace(rule.When)) { problems.Add($"{here}: a rule has no When"); return; }
        try { FathomPredicates.Compile(rule.When); }
        catch (ArgumentException failure) { problems.Add($"{here}:When: {failure.Message}"); }
    }

    /// <summary>One level of the tree — an environment or a scope — its own words, its rows, and the levels beneath.</summary>
    private static void Level(string here, IFathomScopeWords level, FathomConfig configuration, List<string> problems)
    {
        if (level.InFlight is { } inFlight and < 1) problems.Add($"{here}:InFlight must be at least 1, not {inFlight}");
        if (level.Timeout is { } patience && patience <= TimeSpan.Zero) problems.Add($"{here}:Timeout: {patience} is not a wait; it must be positive");
        if (level.Retries is { } retries and (< 0 or > 16)) problems.Add($"{here}:Retries must be 0 to 16, not {retries}");
        if (level.MaxRepetitions is { } page and < 1) problems.Add($"{here}:MaxRepetitions must be at least 1, not {page}; a page of nothing walks nowhere");
        if (level.Rate is { } rate and <= 0) problems.Add($"{here}:Rate must be positive, not {rate}");
        if (level.Interval is { } cadence && cadence <= TimeSpan.Zero) problems.Add($"{here}:Interval: {cadence} is not a cadence; it must be positive");
        if (level.Discover is { Service: { Length: > 0 } service } && System.Net.IPNetwork.TryParse(service, out System.Net.IPNetwork network))
        {
            if (network.BaseAddress.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) problems.Add($"{here}:Discover:Service: only an IPv4 network can be swept");
            else if (network.PrefixLength < SnmpNetworkEndpoints.NarrowestPrefix) problems.Add($"{here}:Discover:Service: a sweep of {service} is wider than /{SnmpNetworkEndpoints.NarrowestPrefix} and is refused");
        }

        // Any other source is a name, bare or after a scheme. A name with white space in it is one no resolver has, so
        // it is refused here rather than logged at every resolution (beta PSB-012).
        if (level.Discover is { Service: { Length: > 0 } source } && !string.IsNullOrWhiteSpace(source) && source.Any(char.IsWhiteSpace))
            problems.Add($"{here}:Discover:Service: '{source}' is not a source; name a network in CIDR notation (10.40.0.0/22), a seed (lldp://core-1, arp://core-1), a service or a hostname");

        // A network named here is checked the way Agents:Communities' are: IPNetwork parses it, or the deployment
        // stops with the path to the typo -- rather than an exploration silently refusing every neighbour it
        // reaches because '10.0.0/8' is not a network.
        foreach (string space in level.Discover?.Networks ?? [])
            if (!System.Net.IPNetwork.TryParse(space, out _))
                problems.Add($"{here}:Discover:Networks: '{space}' is not a network in CIDR notation");

        // A neighbour source is the one source with no extent of its own: a sweep is a prefix, the Services:
        // section is a list somebody wrote, a hostname is one device, but lldp:// follows whatever the devices
        // advertise and arp:// whatever they have talked to. So it must say where it may discover into, and saying nothing is refused here rather than at
        // the first pass -- a config whose reach nobody can predict should not start. Asking for every
        // address there is stays available, as something a config asks for out loud.
        if (level.Discover is { Service: { Length: > 0 } neighbours } discovery
            && FathomDiscoverOptions.IsNeighborSource(neighbours)
            && discovery.Networks.Count == 0)
            problems.Add($"{here}:Discover:Networks: a neighbour source ('{neighbours}') must name the networks it may discover into, in CIDR notation; '0.0.0.0/0' and '::/0' together ask for every address there is, and '0.0.0.0/0' alone leaves out a neighbour that has only IPv6");
        Breaker(here, level.Breaker, level.Deadline, level.Timeout, problems);
        if (level.Discover is { } discover) Leaf($"{here}:Discover", new FathomDiscoverOptionsValidator().Validate(null, discover), problems);
        Assigned(here, level.Policies, level.Exempt, configuration, problems);
        Resilience(here, level.Resilience, configuration, problems);
        foreach ((string key, SnmpTargetOptions target) in level.Targets) Target($"{here}:Targets:{key}", key, target, configuration, problems);
        for (int i = 0; i < level.Variables.Count; i++) Variable($"{here}:Variables:{i}", level.Variables[i], configuration, problems);

        foreach ((string key, FathomScopeOptions scope) in level.Scopes) Level($"{here}:Scopes:{key}", scope, configuration, problems);
    }

    // Every scope path beneath one level, each segment a name: an empty segment (east//rack-3, /east, east/) is a
    // typo that would otherwise compose a scope with no name.
    private static void ScopePaths(string here, string prefix, IDictionary<string, FathomScopeOptions> scopes, Dictionary<string, string> paths, List<string> problems)
    {
        foreach ((string key, FathomScopeOptions scope) in scopes)
        {
            string at = $"{here}:Scopes:{key}";
            if (FathomScopePath.Segments(key).Any(string.IsNullOrWhiteSpace))
            {
                problems.Add($"{at}: a scope path is names separated by '{FathomScopePath.Separator}', and '{key}' has an empty one");
                continue;
            }

            string path = prefix.Length == 0 ? key : $"{prefix}{FathomScopePath.Separator}{key}";
            if (!paths.TryAdd(path, at))
                problems.Add($"{at}: the scope '{path}' is already declared at {paths[path]}; a path names one scope, so say it once");
            ScopePaths(at, path, scope.Scopes, paths, problems);
        }
    }

    // A name assigned here must be a name the config declares: an assignment of nothing is a typo, and the
    // policy the operator meant is not in force while it stands.
    private static void Assigned(string here, IList<string> policies, IList<string> exempt, FathomConfig configuration, List<string> problems)
    {
        foreach (string policy in policies)
            if (!configuration.Policies.ContainsKey(policy)) problems.Add($"{here}:Policies: names policy '{policy}', which the config does not declare");
        foreach (string policy in exempt)
            if (!configuration.Policies.ContainsKey(policy)) problems.Add($"{here}:Exempt: names policy '{policy}', which the config does not declare");
    }

    // The same rule for a level's resilience: a pipeline named and not declared is a typo, and the exchange the
    // operator meant to protect is not protected while it stands.
    private static void Resilience(string here, IList<string> names, FathomConfig configuration, List<string> problems)
    {
        foreach (string name in names)
            if (!configuration.Resilience.ContainsKey(name)) problems.Add($"{here}:Resilience: names resilience '{name}', which the config does not declare");
    }

    // A declared pipeline is checked the way Polly checks it -- by building it -- so a MaxRetryAttempts of zero or a
    // FailureRatio above one is refused at start naming the key, with Polly's own words, and never at the first exchange.
    private static void Pipelines(FathomConfig configuration, List<string> problems)
    {
        foreach ((string name, FathomResilienceOptions pipeline) in configuration.Resilience)
        {
            string here = $"Fathom:Resilience:{name}";
            if (pipeline.Empty)
            {
                problems.Add($"{here}: states no strategy (Retry, Timeout, CircuitBreaker, RateLimiter), so it would change nothing");
                continue;
            }

            foreach ((string key, Action<ResiliencePipelineBuilder> add) in (ReadOnlySpan<(string, Action<ResiliencePipelineBuilder>)>)[
                ("Timeout", builder => { if (pipeline.Timeout is { } timeout) builder.AddTimeout(timeout); }),
                ("RateLimiter", builder => { if (pipeline.RateLimiter is { } limiter) builder.AddRateLimiter(limiter); }),
                ("CircuitBreaker", builder => { if (pipeline.CircuitBreaker is { } breaker) builder.AddCircuitBreaker(breaker); }),
                ("Retry", builder => { if (pipeline.Retry is { } retry) builder.AddRetry(retry); })])
            {
                try { add(new ResiliencePipelineBuilder()); }
                catch (System.ComponentModel.DataAnnotations.ValidationException invalid) { problems.Add($"{here}:{key}: {invalid.Message.ReplaceLineEndings(" ")}"); }
            }
        }
    }

    // What a generated leaf validator found, each failure placed where it is in the config.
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

    private static void Target(string path, string key, SnmpTargetOptions target, FathomConfig configuration, List<string> problems)
    {
        // The key is the target's name and the path names it, so the place an operator goes to is the place said.
        string here = path;
        string address = target.AddressOr(key);

        // Parsed here rather than left to fail at the first poll: an unparseable endpoint in a file is a
        // typo, and a typo should stop a deployment starting rather than make one device silently mute.
        try
        {
            _ = SnmpAddress.Parse(address, target.Channel?.Port ?? 161);
        }
        catch (Exception failure) when (failure is FormatException or ArgumentException)
        {
            problems.Add($"{here}: '{address}' is not an address ({failure.Message})");
        }

        // Port, Retries, InFlight and the breaker's ranges are the channel's annotations, generated.
        if (target.Channel is { } channel) Leaf($"{here}:Channel", new SnmpChannelOptionsValidator().Validate(null, channel), problems);
        Breaker($"{here}:Channel", target.Channel?.Breaker, target.Channel?.Deadline, target.Channel?.Timeout, problems, ranges: false);

        // The row says the wire words as every level does (M6). Their ranges are the channel's annotations, so
        // the row's words are checked as the channel block they mean; the deadline rule sees both places.
        var row = new SnmpChannelOptions { Timeout = target.Timeout, Retries = target.Retries, MaxRepetitions = target.MaxRepetitions, Breaker = target.Breaker, Deadline = target.Deadline, InFlight = target.InFlight, Rate = target.Rate };
        Leaf(here, new SnmpChannelOptionsValidator().Validate(null, row), problems);
        Breaker(here, target.Breaker, target.Deadline ?? target.Channel?.Deadline, target.Timeout ?? target.Channel?.Timeout, problems, ranges: false);

        // One word, one place: a row and its Channel are the same level, so a word said in both has no nearer
        // one to win, and the config is asked to say it once.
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
        if ((target.Timeout ?? target.Channel?.Timeout) is { } patience && patience <= TimeSpan.Zero) problems.Add($"{here}:Timeout: {patience} is not a wait; it must be positive");
        if (target.Interval is { } cadence && cadence <= TimeSpan.Zero) problems.Add($"{here}:Interval: {cadence} is not a cadence; it must be positive");
        Assigned(here, target.Policies, target.Exempt, configuration, problems);
        Resilience(here, target.Resilience, configuration, problems);

        for (int i = 0; i < target.Variables.Count; i++) Variable($"{here}:Variables:{i}", target.Variables[i], configuration, problems);
    }

    private static void Variable(string path, SnmpVariableOptions variable, FathomConfig configuration, List<string> problems)
    {
        if (variable.Objects.Count == 0)
            problems.Add($"{path}: a variable names no Objects; say what to pull");
        foreach (string @object in variable.Objects)
            if (string.IsNullOrWhiteSpace(@object)) problems.Add($"{path}:Objects: an object has no name");
        if (variable.Interval is { } cadence && cadence <= TimeSpan.Zero) problems.Add($"{path}:Interval: {cadence} is not a cadence; it must be positive");
        Assigned(path, variable.Policies, variable.Exempt, configuration, problems);
    }

    /// <summary>Every problem on one line, for a message a person reads once and acts on.</summary>
    internal static string Describe(IEnumerable<string> problems)
    {
        var text = new StringBuilder("the Fathom config is not usable:");
        foreach (string problem in problems) text.Append("\n  • ").Append(problem);
        return text.ToString();
    }
}
