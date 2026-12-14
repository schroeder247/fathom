// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using System.Threading.Channels;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Fathom;

/// <summary>
/// <b>Options a section keeps by name</b>: an environment, a scope, a watch, a policy, a sink, a channel profile, a
/// receiver, an agent -- the rows <see cref="FathomConfigurationExtensions.Add{T}(IDictionary{string, T}, string)"/>
/// adds and continues.
/// </summary>
/// <remarks>
/// A constraint, not a contract. <c>Add(name)</c> is an extension on <see cref="IDictionary{TKey, TValue}"/>, so
/// without it every <c>IDictionary&lt;string, T&gt;</c> in a program that says <c>using Fathom;</c> gained a verb
/// that adds a new <c>T</c>; with it, only Fathom's own sections do.
/// </remarks>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1040:Avoid empty interfaces", Justification = "a generic constraint that keeps the section verbs off every other dictionary; it has nothing to declare")]
public interface IFathomNamedOptions;

/// <summary>
/// <b>The configuration, written in C#.</b> The same options graph a YAML or JSON file binds to and a PowerShell
/// hashtable casts to, built as a chain that descends the tree it describes — because they are one and the
/// same thing, and the proof is <see cref="FathomConfiguration.ToDictionary"/> giving the same dictionary for all
/// four.
/// </summary>
/// <remarks>
/// <para>
/// <b>The root is properties; beneath a property, the chain is a path.</b> Each concern of the context is a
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
///             .Target("core-1", "10.40.1.1", t => t.WithTags("role=core", "vendor=cisco"))));
///     snmp.Watches.Add("core-ifs", w => w.WithInterval(TimeSpan.FromSeconds(30)).WithObjects("ifTable").Where(t => t.Tag("role") == "core"));
///     snmp.Policies.Add("v3-for-core", p => p.Where(t => t.Tag("role") == "core").Modify(s => s.WithUser("ops")));
/// });
/// </code>
/// </example>
public static class FathomConfigurationExtensions
{
    // ── a named section: add a row, or continue one ──────────────────────────────────────────────

    /// <summary>
    /// A row of a named section, configured: an environment, a watch, a policy, a channel profile, a receiver,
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
    // configuration, and the noun names the section it descends into.

    /// <summary>An environment, by name: the top of one address space. A second call with the name continues it.</summary>
    public static FathomConfiguration Environment(this FathomConfiguration configuration, string name, Action<FathomEnvironmentOptions> configure)
        => Set(configuration, o => o.Environments.Add(name, configure));

    /// <summary>A watch, by name: what to collect and how often.</summary>
    public static FathomConfiguration Watch(this FathomConfiguration configuration, string name, Action<FathomWatchOptions> configure)
        => Set(configuration, o => o.Watches.Add(name, configure));

    /// <summary>The context over HTTP — writes <c>Api</c>: where it is mounted, whether the configuration is writable, whether the plane streams.</summary>
    /// <param name="configuration">The configuration.</param>
    /// <param name="configure">Its words.</param>
    public static FathomConfiguration WithApi(this FathomConfiguration configuration, Action<FathomApiOptions> configure)
        => Set(configuration, o => configure(o.Api ??= new FathomApiOptions()));

    /// <summary>A sink, by name: where the data goes, and which of it.</summary>
    /// <param name="configuration">The configuration.</param>
    /// <param name="name">The sink's name.</param>
    /// <param name="configure">Its words: <c>WithKind</c>, <c>Where</c>, <c>WithSetting</c>.</param>
    public static FathomConfiguration Sink(this FathomConfiguration configuration, string name, Action<FathomSinkOptions> configure)
        => Set(configuration, o => o.Sinks.Add(name, configure));

    /// <summary>Which registered kind the sink is — writes <c>Kind</c>.</summary>
    public static FathomSinkOptions WithKind(this FathomSinkOptions sink, string kind) => Set(sink, o => o.Kind = kind);

    /// <summary>Which samples the sink takes — writes <c>Where</c>, in the plane's grammar.</summary>
    public static FathomSinkOptions Where(this FathomSinkOptions sink, string predicate)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(predicate);
        return Set(sink, o => o.Where = o.Where is { Length: > 0 } already ? $"({already}) && ({predicate})" : predicate);
    }

    /// <summary>One of the kind's own words — writes <c>Settings[key]</c>.</summary>
    public static FathomSinkOptions WithSetting(this FathomSinkOptions sink, string key, string value) => Set(sink, o => o.Settings[key] = value);

    /// <summary>
    /// A switch in the sink's settings, written as .NET writes a <see cref="bool"/> — <c>True</c>, <c>False</c> — the text a
    /// file's <c>Rates: true</c> gives through the YAML and JSON providers alike, so code and file say one configuration.
    /// </summary>
    /// <param name="sink">The sink.</param>
    /// <param name="key">The setting.</param>
    /// <param name="value">Its value.</param>
    public static FathomSinkOptions WithSetting(this FathomSinkOptions sink, string key, bool value) => sink.WithSetting(key, value.ToString());

    /// <summary>A policy, by name: a condition and an effect.</summary>
    public static FathomConfiguration Policy(this FathomConfiguration configuration, string name, Action<FathomPolicyOptions> configure)
        => Set(configuration, o => o.Policies.Add(name, configure));

    /// <summary>A channel profile, by name: a way to reach a device, minted on demand, not polled.</summary>
    public static FathomConfiguration Channel(this FathomConfiguration configuration, string name, Action<SnmpChannelProfileOptions> configure)
        => Set(configuration, o => o.Channels.Add(name, configure));

    /// <summary>A notification receiver, by name.</summary>
    public static FathomConfiguration Receiver(this FathomConfiguration configuration, string name, Action<SnmpReceiverOptions> configure)
        => Set(configuration, o => o.Receivers.Add(name, configure));

    /// <summary>An agent this process serves, by name.</summary>
    public static FathomConfiguration Agent(this FathomConfiguration configuration, string name, Action<SnmpAgentOptions> configure)
        => Set(configuration, o => o.Agents.Add(name, configure));

    // ── the root's own words ─────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Declare a USM user a v3 target may name. <c>Add</c>, because it declares a row of the Security section
    /// (the <c>AddPolicy</c> grammar of a declarative config object); a target's <c>WithUser("ops")</c> is the
    /// word that refers to one.
    /// </summary>
    public static FathomConfiguration AddUser(
        this FathomConfiguration configuration, string name, AuthProtocol auth = AuthProtocol.None, string? authPassword = null, PrivProtocol priv = PrivProtocol.None, string? privPassword = null)
        => Set(configuration, o => (o.Security ??= new SnmpSecurityOptions()).Users.Add(new SnmpUserOptions { Name = name, Auth = auth, AuthPassword = authPassword, Priv = priv, PrivPassword = privPassword }));

    /// <summary>The security section: the USM users.</summary>
    public static FathomConfiguration WithSecurity(this FathomConfiguration configuration, Action<SnmpSecurityOptions> configure)
        => Set(configuration, o => configure(o.Security ??= new SnmpSecurityOptions()));

    /// <summary>Where extra MIB modules come from.</summary>
    public static FathomConfiguration WithMibs(this FathomConfiguration configuration, Action<SnmpMibOptions> configure)
        => Set(configuration, o => configure(o.Mibs ??= new SnmpMibOptions()));

    /// <summary>The context's one socket set: how it is sized, and where it binds.</summary>
    public static FathomConfiguration WithExchange(this FathomConfiguration configuration, Action<SnmpExchangeOptions> configure)
        => Set(configuration, o => configure(o.Exchange ??= new SnmpExchangeOptions()));

    /// <summary>The logging policy for everything the context does.</summary>
    public static FathomConfiguration WithLogging(this FathomConfiguration configuration, Action<FathomLoggingOptions> configure)
        => Set(configuration, o => configure(o.Logging ??= new FathomLoggingOptions()));

    /// <summary>
    /// Ask every device what it is when the host starts, follow each neighbour source's seed (<c>lldp://</c>, <c>ospf://</c>,
    /// <c>bgp://</c>, <c>isis://</c>) <paramref name="hops"/> hops out, and ask again <paramref name="every"/> so often — writes <c>Identify</c>.
    /// </summary>
    /// <param name="configuration">The configuration.</param>
    /// <param name="every">How often to ask again; once, at start, when <see langword="null"/>.</param>
    /// <param name="hops">How many cables out to explore from each seed.</param>
    public static FathomConfiguration WithIdentify(this FathomConfiguration configuration, TimeSpan? every = null, int hops = 1)
        => Set(configuration, o => o.Identify = new SnmpIdentifyOptions { Every = every, Hops = hops });

    // ── a part's section: the store's, the AgentX subagents', any a part claims ──────────────────
    //
    // The core does not know a part's options, so it holds the part's section as it was said and hands it back as
    // configuration: the part binds its own options from GetSection, with its own generated binder, and writes them
    // with WithSection. A part's typed verb (WithStore, WithAgentX) is those two calls.

    /// <summary>
    /// <b>A section a part beyond the core reads</b> — <c>Store</c>, <c>AgentX</c>, any a part claims with
    /// <c>AddFathomSection</c> — as this configuration holds it, for the part to bind its options from. Given the part's
    /// <paramref name="options"/> type it reads as the core's own sections do: a duration with its unit (<c>15s</c>), a USM
    /// protocol by net-snmp's name. Empty (<see cref="ConfigurationExtensions.Exists"/> is false) when the configuration
    /// says nothing there.
    /// </summary>
    /// <param name="configuration">The configuration.</param>
    /// <param name="name">The section under <c>Fathom</c>: <c>Store</c>, <c>AgentX</c>.</param>
    /// <param name="options">The part's options type, so its durations and protocols read as written; raw text when <see langword="null"/>.</param>
    public static IConfigurationSection GetSection(this FathomConfiguration configuration, string name, Type? options = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        string part = PartName(name);
        object? held = FathomConfiguration.Plain(configuration.Part(part));
        var tree = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        if (held is not null) tree[part] = held;
        IConfigurationSection section = FathomConfiguration.ToConfiguration(tree).GetSection(part);
        return options is null ? section : FathomClaimedSection.Typed(section, options);
    }

    /// <summary>
    /// <b>Write a part's section on this configuration</b>, replacing what it held there: a file's section, a
    /// hashtable's (<see cref="FathomConfiguration.ToConfiguration"/>), another configuration's
    /// <see cref="GetSection"/>. Nothing in <paramref name="section"/> takes the section away. The section is held as it is
    /// said and is the part's to check: a context or a host that composes this configuration refuses a section no part
    /// it holds claims, naming it, as it refuses any other unknown key.
    /// </summary>
    /// <param name="configuration">The configuration.</param>
    /// <param name="name">The section under <c>Fathom</c>; never one of the core's own, which have their properties.</param>
    /// <param name="section">The section's keys.</param>
    /// <returns>The configuration, so a sibling follows.</returns>
    /// <exception cref="ArgumentException"><paramref name="name"/> is one of the core's own sections, or not a single key.</exception>
    public static FathomConfiguration WithSection(this FathomConfiguration configuration, string name, IConfiguration section)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(section);
        FathomClaimedSection.Hold(configuration, PartName(name), FathomClaimedSection.Said(section));
        return configuration;
    }

    /// <summary>
    /// <b>Write a part's options on this configuration</b> as its section — the one its type declares with
    /// <see cref="FathomSectionAttribute"/> — each key that differs from the options' own defaults, so the configuration
    /// says only what was set. Read through the part's generated JSON contract, so nothing here walks its type by hand.
    /// A part's typed verb is this call after it binds <see cref="GetSection"/>:
    /// <c>configuration.WithSection(options, StoreJson.Default.FathomStoreOptions)</c>.
    /// </summary>
    /// <typeparam name="TOptions">The part's options, marked with the section they are.</typeparam>
    /// <param name="configuration">The configuration.</param>
    /// <param name="options">The options to write.</param>
    /// <param name="contract">The options' generated JSON contract.</param>
    /// <returns>The configuration, so a sibling follows.</returns>
    /// <exception cref="InvalidOperationException"><typeparamref name="TOptions"/> declares no section, or one of the core's.</exception>
    public static FathomConfiguration WithSection<TOptions>(this FathomConfiguration configuration, TOptions options, JsonTypeInfo<TOptions> contract) where TOptions : class
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(contract);
        string name = (typeof(TOptions).GetCustomAttributes(typeof(FathomSectionAttribute), inherit: false).SingleOrDefault() as FathomSectionAttribute)?.Name
            ?? throw new InvalidOperationException($"{typeof(TOptions).Name} declares no section: mark it [FathomSection(\"Name\")] with the section under Fathom it is");
        try
        {
            name = PartName(name);
        }
        catch (ArgumentException core)
        {
            throw new InvalidOperationException($"{typeof(TOptions).Name}: {core.Message}", core);
        }

        FathomClaimedSection.Hold(configuration, name, Beyond(JsonSerializer.SerializeToNode(options, contract), Fresh(contract), contract));
        return configuration;
    }

    // A part's section name: one key, and not one of the core's, which a property of the configuration holds.
    private static string PartName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (name.Contains(ConfigurationPath.KeyDelimiter, StringComparison.Ordinal))
            throw new ArgumentException($"'{name}' is a path; a part's section is one key under Fathom (Store, AgentX)", nameof(name));
        if (FathomConfigurationJson.Default.FathomConfiguration.Properties.FirstOrDefault(key => !key.IsExtensionData && key.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } core)
            throw new ArgumentException($"Fathom:{core.Name} is the core's own section, held by the configuration's {core.Name}; a part's section has a name of its own", nameof(name));
        return name;
    }

    // What a value says beyond its defaults: an object's keys that differ, a map's entries each against a fresh element,
    // and anything else whole where it differs at all. Where the defaults hold nothing for a key -- a section that is null
    // until set (AgentX's Master), a map's entry -- the key being there is itself what was said: when nothing beneath it
    // differs from a fresh one, it is written whole rather than dropped, so `Master = new()` stays a master.
    private static JsonNode? Beyond(JsonNode? said, JsonNode? defaults, JsonTypeInfo? contract, bool present = false)
    {
        if (said is JsonObject written && contract?.Kind is JsonTypeInfoKind.Object or JsonTypeInfoKind.Dictionary)
        {
            JsonTypeInfo? element = contract.Kind is JsonTypeInfoKind.Dictionary && contract.ElementType is { } type ? contract.Options.GetTypeInfo(type) : null;
            var kept = new JsonObject();
            foreach ((string key, JsonNode? value) in written)
            {
                JsonTypeInfo? inner = contract.Kind is JsonTypeInfoKind.Dictionary
                    ? element
                    : contract.Properties.FirstOrDefault(property => property.Name == key) is { } property ? contract.Options.GetTypeInfo(property.PropertyType) : null;
                JsonNode? defaulted = (defaults as JsonObject)?[key];
                if (Beyond(value, defaulted ?? Fresh(inner), inner, present: defaulted is null) is { } differs) kept[key] = differs;
            }

            return kept.Count > 0 ? kept : present && written.Count > 0 ? written.DeepClone() : null;
        }

        return said is null || JsonNode.DeepEquals(said, defaults) ? null : said.DeepClone();
    }

    // A fresh value of a contract's type, written: what an object or a map entry says when nothing was set on it.
    private static JsonNode? Fresh(JsonTypeInfo? contract)
        => contract?.CreateObject?.Invoke() is { } fresh ? JsonSerializer.SerializeToNode(fresh, contract) : null;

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

    /// <summary>The community every target beneath answers to.</summary>
    public static T WithCommunity<T>(this T words, string community) where T : class, ISnmpReachWords => Set(words, o => o.Community = community);

    /// <summary>The protocol version every target beneath speaks.</summary>
    public static T WithVersion<T>(this T words, SnmpVersion version) where T : class, ISnmpReachWords => Set(words, o => o.Version = version);

    /// <summary>The USM user, by the name the security section gives it, for every target beneath. Naming one means v3.</summary>
    public static T WithUser<T>(this T words, string user) where T : class, ISnmpReachWords => Set(words, o => o.User = user);

    // ── what a scope says, and an environment is the outermost scope ─────────────────────────────

    /// <summary>What to call it, when its key in the configuration is not what an operator calls it.</summary>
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
    /// A branch every target beneath watches. Said as well as, never instead of, what the levels above and
    /// below say — "which objects does this device have" is a question whose answer is a set.
    /// </summary>
    /// <param name="words">The environment or a scope.</param>
    /// <param name="oidPrefix">The branch: a MIB name or an OID.</param>
    /// <param name="configure">Its own cadence, if it has one.</param>
    public static T Variable<T>(this T words, string oidPrefix, Action<SnmpVariableOptions>? configure = null) where T : class, IFathomScopeWords
        => Set(words, o => o.Variables.Add(NewVariable(oidPrefix, configure)));

    /// <summary>A scope beneath this one, configured; the chain stays here, so a sibling follows.</summary>
    /// <param name="words">The environment or a scope.</param>
    /// <param name="name">What to call it.</param>
    /// <param name="configure">Its words, its scopes and its targets.</param>
    public static T Scope<T>(this T words, string name, Action<FathomScopeOptions> configure) where T : class, IFathomScopeWords
    {
        ArgumentNullException.ThrowIfNull(configure);
        return Set(words, o => configure(o.Scopes.Add(name)));
    }

    /// <summary>A target held here, configured; the chain stays here, so a sibling follows.</summary>
    /// <param name="words">The environment or a scope.</param>
    /// <param name="name">What an operator calls it.</param>
    /// <param name="address">Where it is: <c>host</c>, <c>host:port</c>, or <c>[::1]:161</c>.</param>
    /// <param name="configure">Its own words, if it has any.</param>
    public static T Target<T>(this T words, string name, string address, Action<SnmpTargetOptions>? configure = null) where T : class, IFathomScopeWords
        => Set(words, o => o.Targets.Add(NewTarget(name, address, configure)));

    /// <summary>A target held here — the handle, to descend from later: <c>var core = hq.Targets.Add("core-1", "10.40.1.1");</c>.</summary>
    /// <param name="targets">The level's targets.</param>
    /// <param name="name">What an operator calls it.</param>
    /// <param name="address">Where it is.</param>
    public static SnmpTargetOptions Add(this IList<SnmpTargetOptions> targets, string name, string address)
    {
        ArgumentNullException.ThrowIfNull(targets);
        SnmpTargetOptions target = NewTarget(name, address, null);
        targets.Add(target);
        return target;
    }

    /// <summary>Where this level's targets come from: a service the framework's discovery resolves, and the words every discovered target is spoken to with.</summary>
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

    /// <summary>
    /// Watches in force beneath here, by name — the data collection rules associated at this scope. Named for
    /// the <c>Watches</c> key it writes, as a policy's <c>WithWatches</c> is: <c>Watch</c> is the root's word
    /// that declares a watch, and the verb that starts one running.
    /// </summary>
    public static T WithWatches<T>(this T words, params IEnumerable<string> watches) where T : class, IFathomScopeWords
        => Set(words, o => { foreach (string watch in watches) o.Watches.Add(watch); });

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
    /// there is. A neighbour source (<c>lldp://</c>, <c>ospf://</c>, <c>bgp://</c>, <c>isis://</c>) must name at least one: it is the one source with no extent
    /// of its own, so the configuration states its reach rather than the estate deciding it.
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

    /// <summary>A branch this device watches, added to the ones the levels above it watch.</summary>
    public static SnmpTargetOptions Variable(this SnmpTargetOptions target, string oidPrefix, Action<SnmpVariableOptions>? configure = null)
        => Set(target, o => o.Variables.Add(NewVariable(oidPrefix, configure)));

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

    /// <summary>Watches in force at this target, by name.</summary>
    public static SnmpTargetOptions WithWatches(this SnmpTargetOptions target, params IEnumerable<string> watches)
        => Set(target, o => { foreach (string watch in watches) o.Watches.Add(watch); });

    // ── a branch ─────────────────────────────────────────────────────────────────────────────────

    /// <summary>This branch's cadence — the deepest tree word, which wins among the tree's.</summary>
    public static SnmpVariableOptions WithInterval(this SnmpVariableOptions variable, TimeSpan interval) => Set(variable, o => o.Interval = interval);

    /// <summary>How wide to spread this branch's first ticks.</summary>
    public static SnmpVariableOptions WithStagger(this SnmpVariableOptions variable, TimeSpan stagger) => Set(variable, o => o.Stagger = stagger);

    /// <summary>This branch's logging policy.</summary>
    public static SnmpVariableOptions WithLogging(this SnmpVariableOptions variable, Action<FathomLoggingOptions> configure) => Set(variable, o => configure(o.Logging ??= new FathomLoggingOptions()));

    /// <summary>Policies in force at this branch, by name: their cadence lands on it, a denial drops it.</summary>
    public static SnmpVariableOptions Assign(this SnmpVariableOptions variable, params IEnumerable<string> policies)
        => Set(variable, o => { foreach (string policy in policies) o.Policies.Add(policy); });

    /// <summary>Policies this branch is exempt from, by name.</summary>
    public static SnmpVariableOptions Exempt(this SnmpVariableOptions variable, params IEnumerable<string> policies)
        => Set(variable, o => { foreach (string policy in policies) o.Exempt.Add(policy); });

    // ── a watch ──────────────────────────────────────────────────────────────────────────────────

    /// <summary>The watch's own cadence, which wins over the tree's wherever the watch is in force.</summary>
    public static FathomWatchOptions WithInterval(this FathomWatchOptions watch, TimeSpan interval) => Set(watch, o => o.Interval = interval);

    /// <summary>How wide to spread this watch's first ticks.</summary>
    public static FathomWatchOptions WithStagger(this FathomWatchOptions watch, TimeSpan stagger) => Set(watch, o => o.Stagger = stagger);

    /// <summary>What the watch collects.</summary>
    public static FathomWatchOptions WithObjects(this FathomWatchOptions watch, params IEnumerable<string> objects)
        => Set(watch, o => { foreach (string name in objects) o.Objects.Add(name); });

    /// <summary>Which devices this watch collects from, wherever the tree put them — writes <c>When</c>.</summary>
    /// <param name="watch">The watch.</param>
    /// <param name="predicate">The selection, e.g. <c>t =&gt; t.Tag("role") == "core"</c>.</param>
    public static FathomWatchOptions Where(this FathomWatchOptions watch, Func<SnmpTarget, bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        return Set(watch, o => o.Rule = o.Rule is { } already ? target => already(target) && predicate(target) : predicate);
    }

    /// <summary>The same selection written as text — what a configuration has, since a file cannot hold a lambda.</summary>
    /// <param name="watch">The watch.</param>
    /// <param name="predicate">The selection, e.g. <c>Tag("role") == "core"</c>.</param>
    public static FathomWatchOptions Where(this FathomWatchOptions watch, string predicate)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(predicate);
        return Set(watch, o => o.Where = o.Where is { Length: > 0 } already ? $"({already}) && ({predicate})" : predicate);
    }

    /// <summary>A rule on the data: when a sample this watch collects says this, log that.</summary>
    public static FathomWatchOptions Rule(this FathomWatchOptions watch, string when, LogLevel level, string message)
        => Set(watch, o => o.Rules.Add(new FathomLogRuleOptions { When = when, Level = level, Message = message }));

    // ── a policy ─────────────────────────────────────────────────────────────────────────────────

    /// <summary>Which devices this policy is about — writes <c>When</c>; every device when never said.</summary>
    /// <param name="policy">The policy.</param>
    /// <param name="condition">The condition, e.g. <c>t =&gt; t.Tag("role") == "core"</c>.</param>
    public static FathomPolicyOptions Where(this FathomPolicyOptions policy, Func<SnmpTarget, bool> condition)
    {
        ArgumentNullException.ThrowIfNull(condition);
        return Set(policy, o => o.Condition = o.Condition is { } already ? target => already(target) && condition(target) : condition);
    }

    /// <summary>The same condition written as text — what a configuration has.</summary>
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

    /// <summary>The same condition written as text — what a configuration has.</summary>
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

    /// <summary>Watches a policy puts in force, by name.</summary>
    public static FathomPolicyAddOptions WithWatches(this FathomPolicyAddOptions add, params IEnumerable<string> watches)
        => Set(add, o => { foreach (string watch in watches) o.Watches.Add(watch); });

    /// <summary>A branch a policy adds to the devices it selects.</summary>
    public static FathomPolicyAddOptions Variable(this FathomPolicyAddOptions add, string oidPrefix, Action<SnmpVariableOptions>? configure = null)
        => Set(add, o => o.Variables.Add(NewVariable(oidPrefix, configure)));

    // ── a channel block, a channel profile, a receiver, an agent, the logging ────────────────────

    /// <summary>Which port, when the address does not carry one.</summary>
    public static SnmpChannelOptions WithPort(this SnmpChannelOptions channel, int port) => Set(channel, o => o.Port = port);

    /// <summary>Where the profile's device is: <c>host</c>, <c>host:port</c>, or <c>[::1]:161</c>.</summary>
    public static SnmpChannelProfileOptions WithAddress(this SnmpChannelProfileOptions profile, string address) => Set(profile, o => o.Address = address);

    /// <summary>A conversation fact of this profile's channel.</summary>
    public static SnmpChannelProfileOptions WithChannel(this SnmpChannelProfileOptions profile, Action<SnmpChannelOptions> configure) => Set(profile, o => configure(o.Channel ??= new SnmpChannelOptions()));

    /// <summary>The community this profile's channel speaks.</summary>
    public static SnmpChannelProfileOptions WithCommunity(this SnmpChannelProfileOptions profile, string community) => Set(profile, o => o.Community = community);

    /// <summary>The protocol version this profile's channel speaks.</summary>
    public static SnmpChannelProfileOptions WithVersion(this SnmpChannelProfileOptions profile, SnmpVersion version) => Set(profile, o => o.Version = version);

    /// <summary>The USM user this profile's channel speaks as.</summary>
    public static SnmpChannelProfileOptions WithUser(this SnmpChannelProfileOptions profile, string user) => Set(profile, o => o.User = user);

    /// <summary>This profile's logging policy — its wire.</summary>
    public static SnmpChannelProfileOptions WithLogging(this SnmpChannelProfileOptions profile, Action<FathomLoggingOptions> configure) => Set(profile, o => configure(o.Logging ??= new FathomLoggingOptions()));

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

    private static SnmpTargetOptions NewTarget(string name, string address, Action<SnmpTargetOptions>? configure)
    {
        var target = new SnmpTargetOptions { Name = name, Address = address };
        configure?.Invoke(target);
        return target;
    }

    private static SnmpVariableOptions NewVariable(string oidPrefix, Action<SnmpVariableOptions>? configure)
    {
        var variable = new SnmpVariableOptions { OidPrefix = oidPrefix };
        configure?.Invoke(variable);
        return variable;
    }
}
