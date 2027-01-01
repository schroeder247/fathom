// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Threading.Channels;
using Fathom.Snmp;
using Microsoft.Extensions.Logging;

namespace Fathom;

/// <summary>
/// <b>The config, written in C#.</b> The same options graph a YAML or JSON file binds to and a PowerShell
/// hashtable casts to, built as a chain that descends the tree it describes — because they are one and the
/// same thing, and the proof is <see cref="FathomConfig.ToDictionary"/> giving the same dictionary for all
/// four.
/// </summary>
/// <remarks>
/// <para>
/// <b>The root is properties; beneath a property, the chain is a path.</b> Each concern of the host is a
/// property of the root — <c>snmp.Environments</c>, <c>snmp.Watches</c>, <c>snmp.Policies</c>,
/// <c>snmp.Receivers</c> — the shape <c>HostApplicationBuilder</c> recommends over a chain of siblings. A
/// named section takes <see cref="Add{T}(IDictionary{string, T}, string, Action{T})"/>; inside, a noun
/// (<c>Scope</c>, <c>Target</c>, <c>Variable</c>) descends and a verb binds to the noun it follows, the way
/// <c>PowerShell.AddCommand(…).AddParameter(…)</c> binds a parameter to the last command added. A noun without a
/// with a lambda keeps the chain where it is, so a sibling follows; <c>Add</c> on a section hands back the row
/// itself, so a path can be held and descended later — <c>var hq = acme.Scopes.Add("hq");</c> — as
/// <c>MapGroup</c> hands back a group.
/// </para>
/// <para>
/// <b>A verb is its key, prefixed <c>With</c></b> — <c>WithInterval</c> writes <c>Interval</c>, <c>WithTimeout</c>
/// writes <c>Timeout</c> — so a reader of the YAML finds the C# and the reverse. The prefix is C#'s, not a
/// choice: a method may not share its name with a property on the same type, and <c>RouteHandlerBuilder</c>
/// answers the same constraint the same way (<c>WithName</c>, <c>WithTags</c>). The two words that are not keys
/// are the two that already have a native name: <c>Where</c> selects, as in LINQ, and writes <c>When</c>.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// services.AddFathom(snmp =>
/// {
///     snmp.AddUser("ops", AuthProtocol.HmacSha256, "auth-pass", PrivProtocol.Aes128, "priv-pass");
///     snmp.Environments.Add("acme", acme => acme
///         .WithTimeout(TimeSpan.FromSeconds(2))
///         .Scope("hq", hq => hq
///             .WithCommunity("hq-ro")
///             .Variable("ifTable", v => v.WithInterval(TimeSpan.FromSeconds(30)))
///             .Target("core-1", "10.40.1.1", t => t.WithTags("role=core", "vendor=cisco"))));
///     snmp.Watches.Add("core-down", w => w.Where(s => s.Object.Name.StartsWith("ifOperStatus")).WithSinks("pager"));
///     snmp.Policies.Add("v3-for-core", p => p.Where(t => t.Tag("role") == "core").Modify(s => s.WithUser("ops")));
/// });
/// </code>
/// </example>
public static class FathomConfigExtensions
{
    // ── a named section: add a row, or continue one ──────────────────────────────────────────────

    /// <summary>
    /// A row of a named section, configured: an environment, a watch, a policy, a receiver,
    /// an agent. A second call with the same name continues that row — the <c>AddHttpClient</c> rule —
    /// because the name is the key and the dictionary is what says so.
    /// </summary>
    /// <param name="section">The section: <c>snmp.Environments</c>, <c>snmp.Watches</c>, …</param>
    /// <param name="name">The row's name.</param>
    /// <param name="configure">The row's words.</param>
    /// <returns>The section, so a sibling follows.</returns>
    public static IDictionary<string, T> Add<T>(this IDictionary<string, T> section, string name, Action<T> configure) where T : class, IFathomNamedOptions, new()
    {
        ArgumentNullException.ThrowIfNull(configure);
        configure(section.Add(name));
        return section;
    }

    /// <summary>The row of that name, added if it was not there — the handle, to descend from later.</summary>
    /// <param name="section">The section.</param>
    /// <param name="name">The row's name.</param>
    public static T Add<T>(this IDictionary<string, T> section, string name) where T : class, IFathomNamedOptions, new()
    {
        ArgumentNullException.ThrowIfNull(section);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (!section.TryGetValue(name, out T? existing)) section[name] = existing = new T();
        return existing;
    }

    // ── the root's sections, as a chain ──────────────────────────────────────────────────────────
    //
    // The same rows the properties reach, as verbs that keep the root -- so one expression can say a whole
    // config, and the noun names the section it descends into.

    /// <summary>An environment, by name: the top of one address space. A second call with the name continues it.</summary>
    public static FathomConfig Environment(this FathomConfig configuration, string name, Action<FathomEnvironmentOptions> configure)
        => Set(configuration, o => o.Environments.Add(name, configure));

    /// <summary>A watch, by name: a subscription to what the variables pull -- its <c>Where</c>, the sinks it feeds, its rules. It polls nothing.</summary>
    public static FathomConfig Watch(this FathomConfig configuration, string name, Action<FathomWatchOptions> configure)
        => Set(configuration, o => o.Watches.Add(name, configure));

    /// <summary>The host over HTTP — writes <c>Api</c>: where it is mounted, whether the config is writable, whether the plane streams.</summary>
    /// <param name="configuration">The config.</param>
    /// <param name="configure">Its words.</param>
    public static FathomConfig WithApi(this FathomConfig configuration, Action<FathomApiOptions> configure)
        => Set(configuration, o => configure(o.Api ??= new FathomApiOptions()));

    /// <summary>A secret store, by name: where the secrets this config refers to (<c>secret://name/…</c>) are kept.</summary>
    /// <param name="configuration">The config.</param>
    /// <param name="name">The store's name.</param>
    /// <param name="configure">Its words: <c>WithKind</c>, <c>WithSetting</c>, <c>WithRefresh</c>, <c>WithAllowed</c>.</param>
    public static FathomConfig SecretStore(this FathomConfig configuration, string name, Action<FathomSecretStoreOptions> configure)
        => Set(configuration, o => o.Secrets.Add(name, configure));

    /// <summary>Which registered kind the store is — writes <c>Kind</c>.</summary>
    public static FathomSecretStoreOptions WithKind(this FathomSecretStoreOptions store, string kind) => Set(store, o => o.Kind = kind);

    /// <summary>One of the kind's own words — writes <c>Settings</c>.</summary>
    public static FathomSecretStoreOptions WithSetting(this FathomSecretStoreOptions store, string key, string value) => Set(store, o => o.Settings[key] = value);

    /// <summary>How often its secrets are read again — writes <c>Refresh</c>.</summary>
    public static FathomSecretStoreOptions WithRefresh(this FathomSecretStoreOptions store, TimeSpan every) => Set(store, o => o.Refresh = every);

    /// <summary>The only secrets the config may read from the store, as paths with wildcards — writes <c>Allow</c>.</summary>
    public static FathomSecretStoreOptions WithAllowed(this FathomSecretStoreOptions store, params IEnumerable<string> patterns)
        => Set(store, o => { foreach (string pattern in patterns) o.Allow.Add(pattern); });

    /// <summary>A sink, by name: where the data goes, and which of it.</summary>
    /// <param name="configuration">The config.</param>
    /// <param name="name">The sink's name.</param>
    /// <param name="configure">Its words: <c>WithKind</c>, <c>Where</c>, <c>WithBuffer</c>, <c>WithSetting</c>.</param>
    public static FathomConfig Sink(this FathomConfig configuration, string name, Action<FathomSinkOptions> configure)
        => Set(configuration, o => o.Sinks.Add(name, configure));

    /// <summary>Which registered kind the sink is — writes <c>Kind</c>.</summary>
    public static FathomSinkOptions WithKind(this FathomSinkOptions sink, string kind) => Set(sink, o => o.Kind = kind);

    /// <summary>Which samples the sink takes — writes <c>Where</c>, in the plane's grammar.</summary>
    public static FathomSinkOptions Where(this FathomSinkOptions sink, string predicate)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(predicate);
        return Set(sink, o => o.Where = o.Where is { Length: > 0 } already ? $"({already}) && ({predicate})" : predicate);
    }

    /// <summary>How many samples may wait for the sink while it is busy — writes <c>Buffer</c>.</summary>
    /// <param name="sink">The sink.</param>
    /// <param name="samples">How many.</param>
    public static FathomSinkOptions WithBuffer(this FathomSinkOptions sink, int samples) => Set(sink, o => o.Buffer = samples);

    /// <summary>One of the kind's own words — writes <c>Settings[key]</c>.</summary>
    public static FathomSinkOptions WithSetting(this FathomSinkOptions sink, string key, string value) => Set(sink, o => o.Settings[key] = value);

    /// <summary>
    /// A switch in the sink's settings, written as .NET writes a <see cref="bool"/> — <c>True</c>, <c>False</c> — the text a
    /// file's <c>Rates: true</c> gives through the YAML and JSON providers alike, so code and file say one config.
    /// </summary>
    /// <param name="sink">The sink.</param>
    /// <param name="key">The setting.</param>
    /// <param name="value">Its value.</param>
    public static FathomSinkOptions WithSetting(this FathomSinkOptions sink, string key, bool value) => sink.WithSetting(key, value.ToString());

    /// <summary>A policy, by name: a condition and an effect.</summary>
    public static FathomConfig Policy(this FathomConfig configuration, string name, Action<FathomPolicyOptions> configure)
        => Set(configuration, o => o.Policies.Add(name, configure));

    /// <summary>
    /// A resilience pipeline, by name — writes <c>Resilience</c>: Polly's strategies in Polly's own options, in force
    /// wherever a level names it (<see cref="WithResilience{T}"/>).
    /// </summary>
    public static FathomConfig Resilience(this FathomConfig configuration, string name, Action<FathomResilienceOptions> configure)
        => Set(configuration, o => o.Resilience.Add(name, configure));

    /// <summary>
    /// What only code can say about a resilience pipeline, on Polly's own builder: a <c>ShouldHandle</c>, an
    /// <c>OnRetry</c>, a hedging strategy. Applied after the strategies the options state; said twice, both apply in order.
    /// </summary>
    public static FathomResilienceOptions Strategies(this FathomResilienceOptions resilience, Action<Polly.ResiliencePipelineBuilder> strategies)
    {
        ArgumentNullException.ThrowIfNull(strategies);
        return Set(resilience, o => o.Strategies = o.Strategies is { } already ? builder => { already(builder); strategies(builder); } : strategies);
    }

    /// <summary>
    /// A device by name, without an environment — writes the top-level <c>Targets</c>, the shorthand for the
    /// <see cref="FathomConfig.DefaultEnvironment"/>'s: <c>snmp.Target("bench", "10.0.0.5")</c>.
    /// </summary>
    /// <param name="configuration">The graph.</param>
    /// <param name="name">What an operator calls it.</param>
    /// <param name="address">Where it is: <c>host</c>, <c>host:port</c>, or <c>[::1]:161</c>.</param>
    /// <param name="configure">Its own words, if it has any.</param>
    public static FathomConfig Target(this FathomConfig configuration, string name, string address, Action<SnmpTargetOptions>? configure = null)
        => Set(configuration, o =>
        {
            if (!o.Targets.TryGetValue(name, out SnmpTargetOptions? target)) o.Targets[name] = target = NewTarget(name, address, null);
            else target.Address = string.Equals(address, name, StringComparison.OrdinalIgnoreCase) ? string.Empty : address ?? string.Empty;
            configure?.Invoke(target);
        });

    /// <summary>A notification receiver, by name.</summary>
    public static FathomConfig Receiver(this FathomConfig configuration, string name, Action<SnmpReceiverOptions> configure)
        => Set(configuration, o => o.Receivers.Add(name, configure));

    /// <summary>An agent this process serves, by name.</summary>
    public static FathomConfig Agent(this FathomConfig configuration, string name, Action<SnmpAgentOptions> configure)
        => Set(configuration, o => o.Agents.Add(name, configure));

    // ── the root's own words ─────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Declare a USM user a v3 target may name. <c>Add</c>, because it declares a row of the Security section
    /// (the <c>AddPolicy</c> grammar of a declarative config object); a target's <c>WithUser("ops")</c> is the
    /// word that refers to one.
    /// </summary>
    public static FathomConfig AddUser(
        this FathomConfig configuration, string name, AuthProtocol auth = AuthProtocol.None, string? authPassword = null, PrivProtocol priv = PrivProtocol.None, string? privPassword = null)
        => Set(configuration, o => (o.Security ??= new SnmpSecurityOptions()).Users.Add(new SnmpUserOptions { Name = name, Auth = auth, AuthPassword = authPassword, Priv = priv, PrivPassword = privPassword }));

    /// <summary>The security section: the USM users.</summary>
    public static FathomConfig WithSecurity(this FathomConfig configuration, Action<SnmpSecurityOptions> configure)
        => Set(configuration, o => configure(o.Security ??= new SnmpSecurityOptions()));

    /// <summary>Where extra MIB modules come from.</summary>
    public static FathomConfig WithMibs(this FathomConfig configuration, Action<SnmpMibOptions> configure)
        => Set(configuration, o => configure(o.Mibs ??= new SnmpMibOptions()));

    /// <summary>The host's one socket set: how it is sized, and where it binds.</summary>
    public static FathomConfig WithExchange(this FathomConfig configuration, Action<SnmpExchangeOptions> configure)
        => Set(configuration, o => configure(o.Exchange ??= new SnmpExchangeOptions()));

    /// <summary>The logging policy for everything the host does.</summary>
    public static FathomConfig WithLogging(this FathomConfig configuration, Action<FathomLoggingOptions> configure)
        => Set(configuration, o => configure(o.Logging ??= new FathomLoggingOptions()));

    /// <summary>What the host's metrics say beyond the defaults: whether they name each device.</summary>
    public static FathomConfig WithTelemetry(this FathomConfig configuration, Action<FathomTelemetryOptions> configure)
        => Set(configuration, o => configure(o.Telemetry ??= new FathomTelemetryOptions()));

    /// <summary>
    /// Ask every device what it is when the host starts, follow each <c>lldp://</c> or <c>arp://</c> seed
    /// <paramref name="hops"/> hops out, and ask again <paramref name="every"/> so often — writes <c>Identify</c>.
    /// </summary>
    /// <param name="configuration">The config.</param>
    /// <param name="every">How often to ask again; once, at start, when <see langword="null"/>.</param>
    /// <param name="hops">How many hops out to explore from each seed.</param>
    public static FathomConfig WithIdentify(this FathomConfig configuration, TimeSpan? every = null, int hops = 1)
        => Set(configuration, o => o.Identify = new SnmpIdentifyOptions { Every = every, Hops = hops });

    // ── what the wire words say, wherever they are said ──────────────────────────────────────────
    //
    // Generic over the interface the words are declared on, so each is written once and chains from an
    // environment, a scope, a channel block and a policy's Set alike, keeping the receiver's type.

    /// <summary>How long one exchange beneath here may take.</summary>
    public static T WithTimeout<T>(this T words, TimeSpan timeout) where T : class, ISnmpWireWords => Set(words, o => o.Timeout = timeout);

    /// <summary>How many retransmits beneath here.</summary>
    public static T WithRetries<T>(this T words, int retries) where T : class, ISnmpWireWords => Set(words, o => o.Retries = retries);

    /// <summary>How many successors each GETBULK step of a walk beneath here asks for (max-repetitions); 25 when nothing says.</summary>
    public static T WithMaxRepetitions<T>(this T words, int maxRepetitions) where T : class, ISnmpWireWords => Set(words, o => o.MaxRepetitions = maxRepetitions);

    /// <summary>The most a whole exchange with any target beneath may take, retransmits included.</summary>
    public static T WithDeadline<T>(this T words, TimeSpan deadline) where T : class, ISnmpWireWords => Set(words, o => o.Deadline = deadline);

    /// <summary>The most exchanges one target may have outstanding at once; others wait their turn.</summary>
    public static T WithInFlight<T>(this T words, int inFlight) where T : class, ISnmpWireWords => Set(words, o => o.InFlight = inFlight);

    /// <summary>The most exchanges a second one target may be asked; others wait their turn.</summary>
    public static T WithRate<T>(this T words, double perSecond) where T : class, ISnmpWireWords => Set(words, o => o.Rate = perSecond);

    /// <summary>A circuit breaker over every target beneath: leave a device alone once this share of exchanges fails.</summary>
    public static T WithBreaker<T>(this T words, Action<FathomBreakerOptions>? configure = null) where T : class, ISnmpWireWords
        => Set(words, o =>
        {
            // Not `configure?.Invoke(o.Breaker ??= new())`: a null-conditional call skips its arguments too,
            // so WithBreaker() with no delegate would never create the breaker it names.
            o.Breaker ??= new FathomBreakerOptions();
            configure?.Invoke(o.Breaker);
        });

    // ── and the credential, wherever it is said ──────────────────────────────────────────────────

    /// <summary>
    /// The named resilience pipelines every exchange with the targets beneath is made through, outermost first —
    /// writes <c>Resilience</c>, replacing what this level said before. The nearest level that names any wins.
    /// </summary>
    public static T WithResilience<T>(this T words, params string[] names) where T : class, ISnmpReachWords
    {
        ArgumentNullException.ThrowIfNull(names);
        return Set(words, o =>
        {
            o.Resilience.Clear();
            foreach (string name in names) o.Resilience.Add(name);
        });
    }

    /// <summary>The community every target beneath answers to.</summary>
    public static T WithCommunity<T>(this T words, string community) where T : class, ISnmpReachWords => Set(words, o => o.Community = community);

    /// <summary>The protocol version every target beneath speaks.</summary>
    public static T WithVersion<T>(this T words, SnmpVersion version) where T : class, ISnmpReachWords => Set(words, o => o.Version = version);

    /// <summary>The USM user, by the name the security section gives it, for every target beneath. Naming one means v3.</summary>
    public static T WithUser<T>(this T words, string user) where T : class, ISnmpReachWords => Set(words, o => o.User = user);

    // ── what a scope says, and an environment is the outermost scope ─────────────────────────────

    /// <summary>What to call it, when its key in the config is not what an operator calls it.</summary>
    public static T WithName<T>(this T words, string name) where T : class, IFathomScopeWords => Set(words, o => o.Name = name);

    /// <summary>The cadence beneath here, for a watch that names none of its own, unless a level nearer the device says otherwise.</summary>
    public static T WithInterval<T>(this T words, TimeSpan interval) where T : class, IFathomScopeWords => Set(words, o => o.Interval = interval);

    /// <summary>How wide to spread the first ticks of everything beneath.</summary>
    public static T WithStagger<T>(this T words, TimeSpan stagger) where T : class, IFathomScopeWords => Set(words, o => o.Stagger = stagger);

    /// <summary>The logging policy from here down.</summary>
    public static T WithLogging<T>(this T words, Action<FathomLoggingOptions> configure) where T : class, IFathomScopeWords
    {
        ArgumentNullException.ThrowIfNull(configure);
        return Set(words, o => configure(o.Logging ??= new FathomLoggingOptions()));
    }

    /// <summary>
    /// A variable every target beneath polls: <paramref name="object"/>, and whatever <paramref name="configure"/> adds
    /// (<c>v =&gt; v.WithObjects("sysName").WithInterval(...)</c>). Said as well as, never instead of, what the levels
    /// above and below say — "what does this device poll" is a question whose answer is a set.
    /// </summary>
    /// <param name="words">The environment or a scope.</param>
    /// <param name="object">What to poll: a MIB name (<c>sysUpTime</c>, <c>ifTable</c>) or an OID.</param>
    /// <param name="configure">More objects, its own cadence, its policies.</param>
    public static T Variable<T>(this T words, string @object, Action<SnmpVariableOptions>? configure = null) where T : class, IFathomScopeWords
        => Set(words, o => o.Variables.Add(NewVariable(@object, configure)));

    /// <summary>A scope beneath this one, configured; the chain stays here, so a sibling follows.</summary>
    /// <param name="words">The environment or a scope.</param>
    /// <param name="name">What to call it.</param>
    /// <param name="configure">Its words, its scopes and its targets.</param>
    public static T Scope<T>(this T words, string name, Action<FathomScopeOptions> configure) where T : class, IFathomScopeWords
    {
        ArgumentNullException.ThrowIfNull(configure);
        return Set(words, o => configure(o.Scopes.Add(name)));
    }

    /// <summary>A target held here, configured; the chain stays here, so a sibling follows. Targets are keyed by name,
    /// so a name said twice at one level is one target, configured again, as a scope declared twice is one scope.</summary>
    /// <param name="words">The environment or a scope.</param>
    /// <param name="name">What an operator calls it.</param>
    /// <param name="address">Where it is: <c>host</c>, <c>host:port</c>, or <c>[::1]:161</c>.</param>
    /// <param name="configure">Its own words, if it has any.</param>
    public static T Target<T>(this T words, string name, string address, Action<SnmpTargetOptions>? configure = null) where T : class, IFathomScopeWords
        => Set(words, o =>
        {
            if (!o.Targets.TryGetValue(name, out SnmpTargetOptions? target)) o.Targets[name] = target = NewTarget(name, address, null);
            else target.Address = string.Equals(address, name, StringComparison.OrdinalIgnoreCase) ? string.Empty : address ?? string.Empty;
            configure?.Invoke(target);
        });

    /// <summary>A target held here — the handle, to descend from later: <c>var core = hq.Targets.Add("core-1", "10.40.1.1");</c>.</summary>
    /// <param name="targets">The level's targets.</param>
    /// <param name="name">What an operator calls it.</param>
    /// <param name="address">Where it is.</param>
    public static SnmpTargetOptions Add(this IDictionary<string, SnmpTargetOptions> targets, string name, string address)
    {
        ArgumentNullException.ThrowIfNull(targets);
        SnmpTargetOptions target = NewTarget(name, address, null);
        targets.Add(name, target);
        return target;
    }

    /// <summary>Where this level's targets come from: a service the framework's discovery resolves, and the words every discovered target is spoken to with.</summary>
    /// <remarks>A network (<c>10.0.0.0/24</c>) is scanned: every host address becomes a target, and each read or poll over the scope asks them all.</remarks>
    public static T Discover<T>(this T words, string service, Action<FathomDiscoverOptions>? configure = null) where T : class, IFathomScopeWords
        => Set(words, o =>
        {
            o.Discover ??= new FathomDiscoverOptions();
            o.Discover.Service = service;
            configure?.Invoke(o.Discover);
        });

    /// <summary>Policies in force beneath here, by name — <c>New-AzPolicyAssignment</c> at this scope.</summary>
    public static T Assign<T>(this T words, params IEnumerable<string> policies) where T : class, IFathomScopeWords
        => Set(words, o => { foreach (string policy in policies) o.Policies.Add(policy); });

    /// <summary>Policies everything beneath here is exempt from, by name, whatever assigned them above.</summary>
    public static T Exempt<T>(this T words, params IEnumerable<string> policies) where T : class, IFathomScopeWords
        => Set(words, o => { foreach (string policy in policies) o.Exempt.Add(policy); });

    /// <summary>This environment's own socket set: bound to the address that reaches its address space.</summary>
    public static FathomEnvironmentOptions WithExchange(this FathomEnvironmentOptions environment, Action<SnmpExchangeOptions> configure)
        => Set(environment, o => configure(o.Exchange ??= new SnmpExchangeOptions()));

    /// <summary>What every device a sweep or a service finds is called — <c>"source=sweep"</c>, <c>"site=branch"</c>, or a bare <c>"candidate"</c>.</summary>
    public static FathomDiscoverOptions WithTags(this FathomDiscoverOptions discover, params IEnumerable<string> tags)
    {
        ArgumentNullException.ThrowIfNull(tags);
        return Set(discover, o => Label(o.Tags, tags));
    }

    /// <summary>The community every discovered device answers to.</summary>
    public static FathomDiscoverOptions WithCommunity(this FathomDiscoverOptions discover, string community) => Set(discover, o => o.Community = community);

    /// <summary>
    /// The networks this source may discover into — <c>"10.0.0.0/8"</c>, or <c>"0.0.0.0/0"</c> for every address
    /// there is. A neighbour source (<c>lldp://</c>, <c>arp://</c>) must name at least one: it is the one source with no extent
    /// of its own, so the config states its reach rather than the estate deciding it.
    /// </summary>
    public static FathomDiscoverOptions WithNetworks(this FathomDiscoverOptions discover, params IEnumerable<string> networks)
    {
        ArgumentNullException.ThrowIfNull(networks);
        return Set(discover, o => { foreach (string network in networks) o.Networks.Add(network); });
    }

    /// <summary>The USM user every discovered device is spoken to as.</summary>
    public static FathomDiscoverOptions WithUser(this FathomDiscoverOptions discover, string user) => Set(discover, o => o.User = user);

    // ── a target ─────────────────────────────────────────────────────────────────────────────────

    /// <summary>This device's cadence, for a watch that names none of its own.</summary>
    public static SnmpTargetOptions WithInterval(this SnmpTargetOptions target, TimeSpan interval) => Set(target, o => o.Interval = interval);

    /// <summary>How wide to spread this device's branches.</summary>
    public static SnmpTargetOptions WithStagger(this SnmpTargetOptions target, TimeSpan stagger) => Set(target, o => o.Stagger = stagger);

    /// <summary>A conversation fact: the port, the timeout, the retries of this device's channel.</summary>
    public static SnmpTargetOptions WithChannel(this SnmpTargetOptions target, Action<SnmpChannelOptions> configure) => Set(target, o => configure(o.Channel ??= new SnmpChannelOptions()));

    /// <summary>A variable this device polls, added to the ones the levels above it declare.</summary>
    public static SnmpTargetOptions Variable(this SnmpTargetOptions target, string @object, Action<SnmpVariableOptions>? configure = null)
        => Set(target, o => o.Variables.Add(NewVariable(@object, configure)));

    /// <summary>This device's logging policy.</summary>
    public static SnmpTargetOptions WithLogging(this SnmpTargetOptions target, Action<FathomLoggingOptions> configure) => Set(target, o => configure(o.Logging ??= new FathomLoggingOptions()));

    /// <summary>The community this device answers to.</summary>
    public static SnmpTargetOptions WithCommunity(this SnmpTargetOptions target, string community) => Set(target, o => o.Community = community);

    /// <summary>The protocol version this device speaks.</summary>
    public static SnmpTargetOptions WithVersion(this SnmpTargetOptions target, SnmpVersion version) => Set(target, o => o.Version = version);

    /// <summary>The USM user this device is spoken to as. Naming one means v3.</summary>
    public static SnmpTargetOptions WithUser(this SnmpTargetOptions target, string user) => Set(target, o => o.User = user);

    /// <summary>
    /// What this device is — labels a condition can select on, spelled the way <c>az … --tags</c> spells
    /// them: <c>"site=dc-a"</c>, <c>"role=core"</c>, or a bare <c>"poe"</c> for a label with nothing beside
    /// its name. Added to whatever the device already carries; a key stated again takes the new value.
    /// </summary>
    /// <remarks>
    /// One spelling on purpose. A <c>(key, value)</c> overload beside this one made <c>.WithTags("core", "poe")</c>
    /// — two labels, as anyone would read it — silently bind to the two-argument form and become <c>core=poe</c>.
    /// </remarks>
    public static SnmpTargetOptions WithTags(this SnmpTargetOptions target, params IEnumerable<string> tags)
    {
        ArgumentNullException.ThrowIfNull(tags);
        return Set(target, o => Label(o.Tags, tags));
    }

    /// <summary>Policies in force at this device, by name.</summary>
    public static SnmpTargetOptions Assign(this SnmpTargetOptions target, params IEnumerable<string> policies)
        => Set(target, o => { foreach (string policy in policies) o.Policies.Add(policy); });

    /// <summary>Policies this device is exempt from, by name.</summary>
    public static SnmpTargetOptions Exempt(this SnmpTargetOptions target, params IEnumerable<string> policies)
        => Set(target, o => { foreach (string policy in policies) o.Exempt.Add(policy); });

    // ── a variable ───────────────────────────────────────────────────────────────────────────────

    /// <summary>More objects this variable polls.</summary>
    public static SnmpVariableOptions WithObjects(this SnmpVariableOptions variable, params IEnumerable<string> objects)
        => Set(variable, o => { foreach (string name in objects) o.Objects.Add(name); });

    /// <summary>This variable's own cadence, which the tree's words do not override.</summary>
    public static SnmpVariableOptions WithInterval(this SnmpVariableOptions variable, TimeSpan interval) => Set(variable, o => o.Interval = interval);

    /// <summary>How wide to spread these objects' first ticks.</summary>
    public static SnmpVariableOptions WithStagger(this SnmpVariableOptions variable, TimeSpan stagger) => Set(variable, o => o.Stagger = stagger);

    /// <summary>This variable's logging policy.</summary>
    public static SnmpVariableOptions WithLogging(this SnmpVariableOptions variable, Action<FathomLoggingOptions> configure) => Set(variable, o => configure(o.Logging ??= new FathomLoggingOptions()));

    /// <summary>Policies in force at this variable, by name: their cadence lands on its objects, a denial drops them.</summary>
    public static SnmpVariableOptions Assign(this SnmpVariableOptions variable, params IEnumerable<string> policies)
        => Set(variable, o => { foreach (string policy in policies) o.Policies.Add(policy); });

    /// <summary>Policies this variable is exempt from, by name.</summary>
    public static SnmpVariableOptions Exempt(this SnmpVariableOptions variable, params IEnumerable<string> policies)
        => Set(variable, o => { foreach (string policy in policies) o.Exempt.Add(policy); });

    // ── a watch ──────────────────────────────────────────────────────────────────────────────────

    /// <summary>The sinks this watch feeds, by name.</summary>
    public static FathomWatchOptions WithSinks(this FathomWatchOptions watch, params IEnumerable<string> sinks)
        => Set(watch, o => { foreach (string sink in sinks) o.Sinks.Add(sink); });

    /// <summary>Which samples this watch admits — writes <c>Where</c>, as code.</summary>
    /// <param name="watch">The watch.</param>
    /// <param name="predicate">The condition, e.g. <c>s =&gt; s.Target == "core-1"</c>.</param>
    public static FathomWatchOptions Where(this FathomWatchOptions watch, Func<SnmpVariableSample, bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        return Set(watch, o => o.Rule = o.Rule is { } already ? sample => already(sample) && predicate(sample) : predicate);
    }

    /// <summary>The same condition written as text — what a config has, since a file cannot hold a lambda.</summary>
    /// <param name="watch">The watch.</param>
    /// <param name="predicate">The condition, e.g. <c>Object.Name.StartsWith("if")</c>.</param>
    public static FathomWatchOptions Where(this FathomWatchOptions watch, string predicate)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(predicate);
        return Set(watch, o => o.Where = o.Where is { Length: > 0 } already ? $"({already}) && ({predicate})" : predicate);
    }

    /// <summary>A rule on the data: when a sample this watch admits says this, raise an alert; and say when it is over.</summary>
    /// <param name="watch">The watch.</param>
    /// <param name="when">The condition, e.g. <c>Value == "down"</c>.</param>
    /// <param name="level">At what level it is logged.</param>
    /// <param name="message">What to say.</param>
    /// <param name="held">How long it must stay true first — writes <c>For</c>.</param>
    /// <param name="repeat">How often to say it again while it stays true; once when not given.</param>
    public static FathomWatchOptions Rule(this FathomWatchOptions watch, string when, LogLevel level, string message, TimeSpan? held = null, TimeSpan? repeat = null)
        => Set(watch, o => o.Rules.Add(new FathomLogRuleOptions { When = when, Level = level, Message = message, For = held, Repeat = repeat }));

    // ── a policy ─────────────────────────────────────────────────────────────────────────────────

    /// <summary>Which devices this policy is about — writes <c>When</c>; every device when never said.</summary>
    /// <param name="policy">The policy.</param>
    /// <param name="condition">The condition, e.g. <c>t =&gt; t.Tag("role") == "core"</c>.</param>
    public static FathomPolicyOptions Where(this FathomPolicyOptions policy, Func<SnmpTarget, bool> condition)
    {
        ArgumentNullException.ThrowIfNull(condition);
        return Set(policy, o => o.Condition = o.Condition is { } already ? target => already(target) && condition(target) : condition);
    }

    /// <summary>The same condition written as text — what a config has.</summary>
    /// <param name="policy">The policy.</param>
    /// <param name="condition">The condition, e.g. <c>Tag("role") == "core"</c>.</param>
    public static FathomPolicyOptions Where(this FathomPolicyOptions policy, string condition)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(condition);
        return Set(policy, o => o.When = o.When is { Length: > 0 } already ? $"({already}) && ({condition})" : condition);
    }

    /// <summary>
    /// Which samples put this policy in force — writes <c>Observed</c>: the policy reacts to what a device
    /// reports, from the sample that matches until a later sample of the same object does not.
    /// </summary>
    /// <param name="policy">The policy.</param>
    /// <param name="condition">The condition over a sample, e.g. <c>s =&gt; s.Value.ToInt64() &gt; 90</c>.</param>
    public static FathomPolicyOptions Observing(this FathomPolicyOptions policy, Func<SnmpVariableSample, bool> condition)
    {
        ArgumentNullException.ThrowIfNull(condition);
        return Set(policy, o => o.ObservedCondition = o.ObservedCondition is { } already ? sample => already(sample) && condition(sample) : condition);
    }

    /// <summary>The same condition written as text — what a config has.</summary>
    /// <param name="policy">The policy.</param>
    /// <param name="condition">The condition, in the plane's grammar: <c>Object.Name == "hrStorageUsed.1" &amp;&amp; Value.ToInt64() &gt; 90</c>.</param>
    public static FathomPolicyOptions Observing(this FathomPolicyOptions policy, string condition)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(condition);
        return Set(policy, o => o.Observed = o.Observed is { Length: > 0 } already ? $"({already}) && ({condition})" : condition);
    }

    /// <summary>How long an observed policy stays in force after its last matching sample.</summary>
    public static FathomPolicyOptions WithHolds(this FathomPolicyOptions policy, TimeSpan holds) => Set(policy, o => o.Holds = holds);

    /// <summary>The effect: change these words on the devices selected, over whatever their rows said.</summary>
    public static FathomPolicyOptions Modify(this FathomPolicyOptions policy, Action<FathomPolicySetOptions> set)
    {
        ArgumentNullException.ThrowIfNull(set);
        return Set(policy, o => { o.Effect = FathomPolicyEffect.Modify; set(o.Set ??= new FathomPolicySetOptions()); });
    }

    /// <summary>The effect: add these labels, watches or branches to the devices selected.</summary>
    public static FathomPolicyOptions Append(this FathomPolicyOptions policy, Action<FathomPolicyAddOptions> add)
    {
        ArgumentNullException.ThrowIfNull(add);
        return Set(policy, o => { o.Effect = FathomPolicyEffect.Append; add(o.Add ??= new FathomPolicyAddOptions()); });
    }

    /// <summary>The effect: the devices selected are not composed while this is in force.</summary>
    public static FathomPolicyOptions Deny(this FathomPolicyOptions policy) => Set(policy, o => o.Effect = FathomPolicyEffect.Deny);

    /// <summary>The effect: say that a device matched, and change nothing.</summary>
    public static FathomPolicyOptions Audit(this FathomPolicyOptions policy, string message, LogLevel level = LogLevel.Information)
        => Set(policy, o => { o.Effect = FathomPolicyEffect.Audit; o.Log = new FathomPolicyLogOptions { Level = level, Message = message }; });

    /// <summary>How often the devices a policy modifies poll — enforcement, over the watch's own cadence.</summary>
    public static FathomPolicySetOptions WithInterval(this FathomPolicySetOptions set, TimeSpan interval) => Set(set, o => o.Interval = interval);

    /// <summary>How wide to spread their first ticks.</summary>
    public static FathomPolicySetOptions WithStagger(this FathomPolicySetOptions set, TimeSpan stagger) => Set(set, o => o.Stagger = stagger);

    /// <summary>Labels a policy appends.</summary>
    public static FathomPolicyAddOptions WithTags(this FathomPolicyAddOptions add, params IEnumerable<string> tags)
    {
        ArgumentNullException.ThrowIfNull(tags);
        return Set(add, o => Label(o.Tags, tags));
    }

    /// <summary>A variable a policy adds to the devices it selects: what they poll as well.</summary>
    public static FathomPolicyAddOptions Variable(this FathomPolicyAddOptions add, string @object, Action<SnmpVariableOptions>? configure = null)
        => Set(add, o => o.Variables.Add(NewVariable(@object, configure)));

    // ── a channel block, a receiver, an agent, the logging ────────────────────

    /// <summary>Which port, when the address does not carry one.</summary>
    public static SnmpChannelOptions WithPort(this SnmpChannelOptions channel, int port) => Set(channel, o => o.Port = port);

    /// <summary>Where the receiver listens: <c>host</c>, <c>host:port</c>, or <c>[::]:162</c>.</summary>
    public static SnmpReceiverOptions WithBind(this SnmpReceiverOptions receiver, string bind) => Set(receiver, o => o.Bind = bind);

    /// <summary>How many notifications may wait, and what happens when the buffer is full.</summary>
    public static SnmpReceiverOptions WithBuffer(this SnmpReceiverOptions receiver, int capacity, BoundedChannelFullMode whenFull = BoundedChannelFullMode.Wait)
        => Set(receiver, o => { o.Buffer = capacity; o.WhenFull = whenFull; });

    /// <summary>Where the agent listens: <c>host</c>, <c>host:port</c>, or <c>[::]:161</c>.</summary>
    public static SnmpAgentOptions WithBind(this SnmpAgentOptions agent, string bind) => Set(agent, o => o.Bind = bind);

    /// <summary>Who may read the agent.</summary>
    public static SnmpAgentOptions WithCommunity(this SnmpAgentOptions agent, string community) => Set(agent, o => o.Community = community);

    /// <summary>Who may write the agent (and read it) — net-snmp's <c>rwcommunity</c>.</summary>
    public static SnmpAgentOptions WithWriteCommunity(this SnmpAgentOptions agent, string community) => Set(agent, o => o.WriteCommunity = community);

    /// <summary>The community a request from <paramref name="network"/> (CIDR) must carry to read the agent; the longest prefix wins.</summary>
    public static SnmpAgentOptions WithNetworkCommunity(this SnmpAgentOptions agent, string network, string community) => Set(agent, o => o.Communities[network] = community);

    /// <summary>The community a request from <paramref name="network"/> (CIDR) writes the agent with — <c>rwcommunity community network</c>.</summary>
    public static SnmpAgentOptions WithNetworkWriteCommunity(this SnmpAgentOptions agent, string network, string community) => Set(agent, o => o.WriteCommunities[network] = community);

    /// <summary>The USM users whose SET the agent applies — net-snmp's <c>rwuser</c>; every other user reads.</summary>
    public static SnmpAgentOptions WithWriteUsers(this SnmpAgentOptions agent, params string[] users)
        => Set(agent, o => { foreach (string user in users) o.WriteUsers.Add(user); });

    /// <summary>What the agent serves: a file holding a variable set's JSON (<see cref="SnmpVariableSet.ToJson"/>).</summary>
    public static SnmpAgentOptions WithServes(this SnmpAgentOptions agent, string path) => Set(agent, o => o.Serves = path);

    /// <summary>The agent's SNMPv3 engine identity, as hex; stable across restarts.</summary>
    public static SnmpAgentOptions WithEngineId(this SnmpAgentOptions agent, string engineId) => Set(agent, o => o.EngineId = engineId);

    /// <summary>How many requests the agent may handle at once.</summary>
    public static SnmpAgentOptions WithConcurrency(this SnmpAgentOptions agent, int concurrency) => Set(agent, o => o.Concurrency = concurrency);

    /// <summary>The level every kind logs at.</summary>
    public static FathomLoggingOptions WithLevel(this FathomLoggingOptions logging, LogLevel level) => Set(logging, o => o.Level = level);

    /// <summary>The level one kind (<see cref="FathomLogKind"/>) logs at.</summary>
    public static FathomLoggingOptions WithKind(this FathomLoggingOptions logging, string kind, LogLevel level) => Set(logging, o => o.Kinds[kind] = level);

    /// <summary>The level one provider, by alias, receives — where it goes.</summary>
    public static FathomLoggingOptions WithProvider(this FathomLoggingOptions logging, string alias, LogLevel level) => Set(logging, o => o.Providers[alias] = level);

    /// <summary>Hold everything at this level and below in the host's log buffer until a poll beneath fails.</summary>
    public static FathomLoggingOptions WithBuffer(this FathomLoggingOptions logging, LogLevel level) => Set(logging, o => o.Buffer = level);

    // ── the shape every word shares ──────────────────────────────────────────────────────────────

    private static T Set<T>(T options, Action<T> apply) where T : class
    {
        ArgumentNullException.ThrowIfNull(options);
        apply(options);
        return options;
    }

    /// <summary><c>key=value</c> or <c>key</c>, into a label map — the one parse every label verb shares.</summary>
    private static void Label(IDictionary<string, string> into, IEnumerable<string> tags)
    {
        foreach (string tag in tags)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(tag);
            int split = tag.IndexOf('=', StringComparison.Ordinal);
            if (split == 0) throw new ArgumentException($"'{tag}' has no key before its '='", nameof(tags));
            if (split < 0) into[tag] = string.Empty;
            else into[tag[..split]] = tag[(split + 1)..];
        }
    }

    // The key is the name; an address the same as the name is left unsaid, as a file would leave it.
    private static SnmpTargetOptions NewTarget(string name, string address, Action<SnmpTargetOptions>? configure)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var target = new SnmpTargetOptions { Address = string.Equals(address, name, StringComparison.OrdinalIgnoreCase) ? string.Empty : address ?? string.Empty };
        configure?.Invoke(target);
        return target;
    }

    private static SnmpVariableOptions NewVariable(string @object, Action<SnmpVariableOptions>? configure)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(@object);
        var variable = new SnmpVariableOptions { Objects = { @object } };
        configure?.Invoke(variable);
        return variable;
    }
}
