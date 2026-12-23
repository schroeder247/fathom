// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.Compliance.Redaction;

namespace Fathom;

// The config's own operations: bind it from any IConfiguration (strict, validated), compose the tree it
// describes, and write it down -- raw for composition, redacted for a reader. They were a separate static class,
// SnmpConfiguration, until "document" became "config": a second type whose name differed from the graph's
// only by its prefix read as a second config. They are static members of the graph instead, the
// TimeSpan.Parse / IPNetwork.Parse shape -- FathomConfig.Bind(section), FathomConfig.Section,
// FathomConfig.ToJson(config) -- so there is one name for one concept.
//
// One rule follows from sharing the bound type: no static PROPERTY here. The configuration binder's source
// generator walks every property of the type it binds, statics included (SYSLIB1100/1101), so a static here is a
// method, a field or a constant -- never a property. The public leaves of the graph stay exactly its keys.
//
// It binds IConfiguration, not a file format: JSON, YAML, environment variables, KeyPerFile and Key Vault all
// arrive through the same interface, so a community string moves to a secret store with no change here.
public sealed partial class FathomConfig
{
    /// <summary>The section an application's config keeps the config under: <c>Fathom</c>.</summary>
    public const string Section = "Fathom";

    /// <summary>The graph a config section describes.</summary>
    /// <param name="section">The configuration root — conventionally the <c>Fathom</c> section.</param>
    public static FathomConfig Bind(IConfiguration section) => Bind(section, claimed: []);

    /// <summary>The graph a config section describes, the sections other parts of Fathom claim left to them.</summary>
    /// <param name="section">The configuration root.</param>
    /// <param name="claimed">The sections claimed with <c>AddFathomSection</c> in the process this binds for.</param>
    /// <param name="secrets">What opens an encrypted secret, where a container exists to say; without one, a token is left for whatever composes the graph to open or refuse.</param>
    internal static FathomConfig Bind(IConfiguration section, IEnumerable<string> claimed, FathomSecretReader? secrets = null)
    {
        ArgumentNullException.ThrowIfNull(section);
        ArgumentNullException.ThrowIfNull(claimed);

        var options = new FathomConfig();
        // Strict: a key the graph does not have is a typo, refused naming every one by its path -- so `Objcets:` fails
        // here rather than watching nothing. A section another part claimed is that part's to bind (CONVENTIONS §2b), so
        // the core binds the rest.
        FathomConfigKeys.Bind(FathomClaimedSection.Unclaimed(section, claimed), options);
        FathomConfigKeys.Refuse(section);

        // Checked here, not at the first poll. An unparseable endpoint or a variable with no Objects is a
        // typo, and a typo should stop a deployment starting -- with the path to it -- rather than make one
        // device silently mute. In DI the same validator runs under ValidateOnStart.
        Microsoft.Extensions.Options.ValidateOptionsResult result =
            new FathomEnvironmentGraphValidator(secrets ?? FathomSecretReader.Unopened).Validate(null, options);

        return result.Failed
            ? throw new InvalidOperationException(
                FathomEnvironmentGraphValidator.Describe(result.Failures ?? [result.FailureMessage ?? "invalid"]))
            : options;
    }

    /// <summary>
    /// <b>The contract a config leaves by when it leaves for a reader, and it cannot carry a credential.</b>
    /// Two faces, because the config has two kinds of exit and one answer cannot serve both:
    /// <list type="bullet">
    /// <item><see cref="ToRedactedDictionary(FathomConfig)"/> / <see cref="ToRedactedJson"/> serialise through <b>this</b>
    /// contract and are what every exit to a <i>reader</i> takes — the HTTP <c>GET /config</c>, and
    /// <c>Export-FathomConfig</c> unless it is given <c>-IncludeSecret</c>.</item>
    /// <item><see cref="ToDictionary"/> / <see cref="ToJson"/> are raw, and are <b>composition currency</b>:
    /// <c>FathomHost.From</c> round-trips a graph through them, so redacting there would compose a tree
    /// whose community really was <c>***</c>. The first attempt at C1 did exactly that and broke composition
    /// in nineteen places.</item>
    /// </list>
    /// A <see cref="JsonTypeInfo"/> carries the resolver of the options it came from, so taking it from here
    /// is what makes the modifier apply; taking it from the generated context would silently skip redaction.
    /// </summary>
    /// <remarks>
    /// The classification does the work, not a list of property names: a secret added to the model tomorrow
    /// is covered by its <c>[Secret]</c> mark alone. Source generation is preserved —
    /// <see cref="JsonSerializerContext"/> is an <see cref="IJsonTypeInfoResolver"/>, so
    /// <see cref="JsonTypeInfoResolver.WithAddedModifier"/> decorates the generated metadata instead of
    /// replacing it with reflection.
    /// </remarks>
    // Polly's strategy options carry code beside their data (ShouldHandle, OnRetry, the generators): code is said
    // through Strategies on Polly's own builder, never in a file, so the config's JSON leaves every delegate
    // out. Declared before the contracts below, which are built over it.
    internal static readonly IJsonTypeInfoResolver Data = JsonTypeInfoResolver.WithAddedModifier(FathomConfigJson.Default, LeaveOutCode);

    internal static readonly JsonSerializerOptions DataOptions = new(FathomConfigJson.Default.Options) { TypeInfoResolver = Data };

    private static readonly JsonTypeInfo<FathomConfig> DataContract = DataOf<FathomConfig>();

    // .NET 11 types the lookup; the LTS has only the Type overload and the cast.
    internal static JsonTypeInfo<T> DataOf<T>() =>
#if NET11_0_OR_GREATER
        DataOptions.GetTypeInfo<T>();
#else
        (JsonTypeInfo<T>)DataOptions.GetTypeInfo(typeof(T));
#endif

    private static void LeaveOutCode(JsonTypeInfo info)
    {
        for (int at = info.Properties.Count - 1; at >= 0; at--)
        {
            if (typeof(Delegate).IsAssignableFrom(info.Properties[at].PropertyType))
                info.Properties.RemoveAt(at);
        }
    }

    private static readonly JsonSerializerOptions RedactingOptions = Redacting(static value => Mask(value, null));

    // One contract per registered redactor, so a Fathom host renders its secrets as its host's redactor does.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Redactor, JsonSerializerOptions> RedactingBy = [];

    private static JsonSerializerOptions Redacting(Func<string, string> mask) => new(FathomConfigJson.Default.Options)
    {
        TypeInfoResolver = JsonTypeInfoResolver.WithAddedModifier(Data, info => RedactClassified(info, mask)),
    };

    // A field, not a property: the configuration binder walks every property of the type it binds, statics included.
    private static readonly JsonTypeInfo<FathomConfig> RedactedContract = Contract(RedactingOptions);

    // .NET 11 types the lookup; the LTS has only the Type overload and the cast.
    private static JsonTypeInfo<FathomConfig> Contract(JsonSerializerOptions options) =>
#if NET11_0_OR_GREATER
        options.GetTypeInfo<FathomConfig>();
#else
        (JsonTypeInfo<FathomConfig>)options.GetTypeInfo(typeof(FathomConfig));
#endif

    /// <summary>
    /// A secret as a redactor renders it — the registered one for <see cref="FathomTaxonomy.Secret"/> — or the
    /// marker when it renders nothing (the <see cref="ErasingRedactor"/> <c>AddFathom</c> registers erases), so a
    /// withheld value never reads as an absent one. A reference to a store is where the secret is, not the secret, and
    /// is shown: a config exported without its secrets then works again as it stands.
    /// </summary>
    /// <param name="value">The secret.</param>
    /// <param name="redactor">The redactor; the marker alone when <see langword="null"/>.</param>
    internal static string Mask(string value, Redactor? redactor)
        => FathomSecretReference.Is(value) ? value : redactor?.Redact(value) is { Length: > 0 } rendered ? rendered : Redaction;

    /// <summary>
    /// Whether a config key reads a secret: its own name is <c>[Secret]</c>-marked (<c>…:Community</c>,
    /// <c>…:AuthPassword</c>), or it is an entry of a marked map (<c>Agents:sim:Communities:10.0.0.0/8</c>).
    /// The marks are the options types' own, registered with <see cref="FathomSecrets"/> like every model's.
    /// </summary>
    /// <param name="key">The key, sections joined by <c>:</c>.</param>
    internal static bool IsSecretKey(string key)
    {
        string name = ConfigurationPath.GetSectionKey(key);
        string? parent = ConfigurationPath.GetParentPath(key);
        return FathomSecrets.IsSecret(name) || (parent is not null && FathomSecrets.IsSecret(ConfigurationPath.GetSectionKey(parent)));
    }

    // The marked models, named (FathomSecrets.Register<T>): naming a type keeps its properties and their marks in a
    // trimmed or native AOT binary, which a scan of the assembly cannot promise. SecretRegistrationTests holds
    // this list to what a scan finds. Said when the graph's type is first touched, so FathomSecrets.Keys is whole
    // before anything reads a key.
    static FathomConfig()
    {
        FathomSecrets.Register<FathomEnvironmentOptions>();                            // FathomLevelOptions' Community, as each level says it
        FathomSecrets.Register<FathomScopeOptions>();
        FathomSecrets.Register<SnmpTargetOptions>();
        FathomSecrets.Register<FathomDiscoverOptions>();
        FathomSecrets.Register<SnmpAgentOptions>();
        FathomSecrets.Register<SnmpUserOptions>();
        FathomSecrets.Register<FathomPolicySetOptions>();
        FathomSecrets.Register<SnmpNotification>();                                    // the parts: a notification's community
    }

    /// <summary>
    /// <b>The config as it may leave the process</b> — the same tree as <see cref="ToDictionary"/> with every
    /// <c>[Secret]</c>-marked value withheld. This is what an HTTP response, a file export or a console render
    /// must use; <see cref="ToDictionary"/> and <see cref="ToJson"/> are the <em>internal</em> currency that
    /// composition, rebinding and round-trip equality depend on, and they keep the credentials because a
    /// config that cannot be rebound is not the same config.
    /// </summary>
    /// <param name="configuration">The options graph.</param>
    public static IReadOnlyDictionary<string, object?> ToRedactedDictionary(FathomConfig configuration)
        => Redacted(configuration, RedactedContract);

    /// <summary>
    /// The config as it may leave the process, every <c>[Secret]</c> value rendered by
    /// <paramref name="redactor"/> — the one a host's <see cref="IRedactorProvider"/> gives for
    /// <see cref="FathomTaxonomy.Secret"/> — or withheld as <c>***</c> where it renders nothing.
    /// </summary>
    /// <param name="configuration">The options graph.</param>
    /// <param name="redactor">The redactor for the secret classification.</param>
    public static IReadOnlyDictionary<string, object?> ToRedactedDictionary(FathomConfig configuration, Redactor redactor)
    {
        ArgumentNullException.ThrowIfNull(redactor);
        return Redacted(configuration, Contract(RedactingBy.GetValue(redactor, static by => Redacting(value => Mask(value, by)))));
    }

    private static IReadOnlyDictionary<string, object?> Redacted(FathomConfig configuration, JsonTypeInfo<FathomConfig> contract)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        JsonNode node = JsonSerializer.SerializeToNode(Origin(configuration), contract)
            ?? throw new InvalidOperationException("the config serialised to nothing");
        return (IReadOnlyDictionary<string, object?>)(Plain(node) ?? new Dictionary<string, object?>());
    }

    /// <summary>
    /// <b>The config as a reader may see it: the same graph, every <c>[Secret]</c> value rendered by the
    /// redactor.</b> What a host's <c>Options</c> is — so <c>Format-List</c>, <c>ConvertTo-Json</c> and every
    /// other view of it show <c>***</c> — while the graph it was made from stays the composition currency: a
    /// view handed back to <see cref="ToDictionary"/> or <see cref="ToJson"/> (an export with
    /// <c>-IncludeSecret</c>, a config piped into a new host) is read as the config it views. That
    /// call is the deliberate one, the config's own <c>Reveal()</c>.
    /// </summary>
    /// <param name="configuration">The options graph.</param>
    /// <param name="redactor">The redactor for the secret classification; the marker when <see langword="null"/>.</param>
    internal static FathomConfig ToRedactedView(FathomConfig configuration, Redactor? redactor)
    {
        IReadOnlyDictionary<string, object?> withheld = redactor is null ? ToRedactedDictionary(configuration) : ToRedactedDictionary(configuration, redactor);
        var view = new FathomConfig();
        // Unvalidated: a withheld key ("***" where hex was) is not a config to compose, only to read.
        ToConfiguration((System.Collections.IDictionary)withheld).Bind(view, binder => binder.ErrorOnUnknownConfiguration = true);
        Views.AddOrUpdate(view, new View(Origin(configuration), Shape(view)));
        return view;
    }

    // A redacted view, mapped to the graph it views and to its own shape when it was made; the table holds
    // nothing alive.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FathomConfig, View> Views = [];

    private sealed record View(FathomConfig Of, string Shape);

    private static string Shape(FathomConfig configuration) => JsonSerializer.Serialize(configuration, DataContract);

    // The graph a view views -- unless the view was edited since, when it is its own config: an edit is kept
    // and its withheld values stay withheld, rather than the edit being lost to the original.
    private static FathomConfig Origin(FathomConfig configuration)
        => Views.TryGetValue(configuration, out View? view) && view.Shape == Shape(configuration) ? view.Of : configuration;

    /// <summary>The redacted config as JSON — <see cref="ToRedactedDictionary(FathomConfig)"/>, written down.</summary>
    /// <param name="configuration">The options graph.</param>
    public static string ToRedactedJson(FathomConfig configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return JsonSerializer.Serialize(Origin(configuration), RedactedContract);
    }

    /// <summary>
    /// Replaces the getter of every <c>[Secret]</c>-marked property, so the value never reaches the writer.
    /// </summary>
    /// <remarks>
    /// <see cref="SecretPosition.Value"/> returns <see langword="null"/>: the host sets
    /// <see cref="JsonIgnoreCondition.WhenWritingNull"/>, so the property leaves the config entirely rather
    /// than appearing as an empty string. <see cref="SecretPosition.Key"/> is the com2sec map, whose
    /// <em>keys</em> are community strings and whose values are group names — dropping the property would
    /// discard the groups too, so the keys are replaced and the shape is kept.
    /// </remarks>
    private static void RedactClassified(JsonTypeInfo info, Func<string, string> mask)
    {
        foreach (JsonPropertyInfo property in info.Properties)
        {
            if (property.AttributeProvider?.GetCustomAttributes(typeof(SecretAttribute), inherit: true)
                is not [SecretAttribute mark] || property.Get is not { } read) continue;

            // A withheld value is written as the marker, not dropped. Dropping it made "there is a community
            // here and you may not see it" indistinguishable from "no community is configured" — two facts an
            // operator reading GET /config has to be able to tell apart, and the one case where confusing
            // them is dangerous: a redacted config read back would inherit some other level's community and
            // poll with it, where the marker earns an authentication failure that names itself.
            //
            // A map whose values are the secrets (an agent's community per network) keeps its keys and withholds
            // each value: the getter must still hand the writer the property's own type, and a string where a
            // map was declared failed the cast for any config with an Agents section (M10).
            property.Get = (mark.Position, property.PropertyType) switch
            {
                (SecretPosition.Key, _) => owner => read(owner) is IDictionary<string, string> map
                    ? map.ToDictionary(_ => Redaction, entry => entry.Value, StringComparer.Ordinal)
                    : null,
                (_, Type type) when typeof(IDictionary<string, string>).IsAssignableFrom(type) => owner => read(owner) is IDictionary<string, string> map
                    ? map.ToDictionary(entry => entry.Key, entry => mask(entry.Value), StringComparer.Ordinal)
                    : null,
                _ => owner => read(owner) is string value ? mask(value) : read(owner) is null ? null : Redaction,
            };
        }
    }

    /// <summary>What a classified key is replaced by — a marker an operator reads as "withheld", not a value.</summary>
    private const string Redaction = "***";

    /// <summary>
    /// The config as the one form every other form is: a tree of dictionaries and lists of plain values —
    /// what a YAML or JSON file parses to, what a PowerShell hashtable is, what the configuration binder
    /// reads. A fluent chain, a file and a hashtable that describe the same environment give the same
    /// dictionary, which is the test of their being one and the same. Empty collections and unset words are
    /// left out, so the dictionary says only what the config said.
    /// </summary>
    /// <param name="configuration">The options graph.</param>
    public static IReadOnlyDictionary<string, object?> ToDictionary(FathomConfig configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        JsonNode node = JsonSerializer.SerializeToNode(Origin(configuration), DataContract)
            ?? throw new InvalidOperationException("the config serialised to nothing");
        return (IReadOnlyDictionary<string, object?>)(Plain(node) ?? new Dictionary<string, object?>());
    }

    /// <summary>The config as JSON — the dictionary, written down.</summary>
    /// <param name="configuration">The options graph.</param>
    public static string ToJson(FathomConfig configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return JsonSerializer.Serialize(Origin(configuration), DataContract);
    }

    /// <summary>
    /// A dictionary — a PowerShell hashtable, what a YAML or JSON parser produced, what <see cref="ToDictionary"/>
    /// gave — as the config the rest of the SDK binds, through <see cref="FathomConfigSource"/>: the
    /// config's own provider, the third sibling of the JSON and YAML ones, holding the tree live.
    /// </summary>
    /// <param name="configuration">The dictionary; nested dictionaries are sections, lists are indexed, everything else is a value.</param>
    public static IConfiguration ToConfiguration(System.Collections.IDictionary configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return new ConfigurationBuilder().Add(new FathomConfigSource(configuration)).Build();
    }

    /// <summary>Bind and validate a dictionary — a hashtable, a parsed file — the way <see cref="Bind(IConfiguration)"/> binds a section.</summary>
    /// <param name="configuration">The dictionary.</param>
    public static FathomConfig Bind(System.Collections.IDictionary configuration) => Bind(ToConfiguration(configuration));

    // A JSON tree as plain dictionaries, lists and values; nothing empty survives.
    private static object? Plain(JsonNode? node) => node switch
    {
        JsonObject o => o.Select(p => (p.Key, Value: Plain(p.Value))).Where(p => p.Value is not null).ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase) is { Count: > 0 } d ? d : null,
        JsonArray a => a.Select(Plain).Where(v => v is not null).ToList() is { Count: > 0 } l ? l : null,
        JsonValue v => v.GetValueKind() switch
        {
            JsonValueKind.String => v.GetValue<string>(),
            JsonValueKind.Number => v.TryGetValue(out long whole) ? (object)whole : v.GetValue<double>(),   // boxed apart: together they are both a double (beta PSX-004)
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null,
        },
        _ => null,
    };

    /// <summary>Every target the config declares, at whatever depth — without building the tree.</summary>
    /// <param name="section">The configuration root.</param>
    /// <param name="secrets">What opens an <c>enc.v1.</c> secret; without one, a target that holds one is refused.</param>
    public static IEnumerable<SnmpTarget> Declared(IConfiguration section, IFathomSecretProtector? secrets = null)
        => Declared(Bind(section), secrets);

    /// <summary>Every target a graph declares, at whatever depth, settled exactly as the tree settles them.</summary>
    /// <param name="options">The graph.</param>
    /// <param name="secrets">What opens an <c>enc.v1.</c> secret; without one, a target that holds one is refused.</param>
    public static IEnumerable<SnmpTarget> Declared(FathomConfig options, IFathomSecretProtector? secrets = null)
        => Settled(options, secrets).Select(static settled => settled.Target);

    /// <summary>
    /// Every target a graph declares, settled exactly as the tree settles them, beside the resilience words the tree
    /// settled for each (<c>Resilience</c>) — without building the tree.
    /// </summary>
    /// <param name="options">The graph.</param>
    /// <param name="secrets">What opens an <c>enc.v1.</c> secret; without one, a target that holds one is refused.</param>
    public static IEnumerable<(SnmpTarget Target, FathomTargetResilience Resilience)> Settled(FathomConfig options, IFathomSecretProtector? secrets = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        return FathomSettlement.Targets(options, FathomSecretReader.Over(secrets));
    }
}

/// <summary>
/// The config's JSON shape, generated: enums by name, nothing null, indented — the same at every export.
/// Public because the shape <i>is</i> the schema of the config: a shell derives its parameters from
/// <c>Default.FathomConfig.Properties</c> (one word per top-level key, typed as the key is), and a
/// schema exporter reads the same metadata — so nothing restates the keys.
/// </summary>
[JsonSourceGenerationOptions(
    WriteIndented = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(FathomConfig))]
public sealed partial class FathomConfigJson : JsonSerializerContext
{
}
