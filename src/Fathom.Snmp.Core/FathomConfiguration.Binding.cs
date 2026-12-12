// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;

using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.Compliance.Redaction;
using Microsoft.Extensions.Logging;

namespace Fathom;

// The configuration's own operations: bind it from any IConfiguration (strict, validated), compose the tree it
// describes, and write it down -- raw for composition, redacted for a reader. They were a separate static class,
// SnmpConfiguration, until "document" became "configuration": a second type whose name differed from the graph's
// only by its prefix read as a second configuration. They are static members of the graph instead, the
// TimeSpan.Parse / IPNetwork.Parse shape -- FathomConfiguration.Bind(section), FathomConfiguration.Section,
// FathomConfiguration.ToJson(configuration) -- so there is one name for one concept.
//
// One rule follows from sharing the bound type: no static PROPERTY here. The configuration binder's source
// generator walks every property of the type it binds, statics included (SYSLIB1100/1101), so a static here is a
// method, a field or a constant -- never a property. The public leaves of the graph stay exactly its keys.
//
// It binds IConfiguration, not a file format: JSON, YAML, environment variables, KeyPerFile and Key Vault all
// arrive through the same interface, so a community string moves to a secret store with no change here.
public sealed partial class FathomConfiguration
{
    /// <summary>The section an application's configuration keeps the configuration under: <c>Fathom</c>.</summary>
    public const string Section = "Fathom";

    /// <summary>The graph a configuration section describes.</summary>
    /// <param name="section">The configuration root — conventionally the <c>Fathom</c> section.</param>
    public static FathomConfiguration Bind(IConfiguration section) => Bind(section, claimed: []);

    /// <summary>The graph a configuration section describes, the sections other parts of Fathom claim left to them.</summary>
    /// <param name="section">The configuration root.</param>
    /// <param name="claimed">The sections claimed with <c>AddFathomSection</c> in the process this binds for.</param>
    internal static FathomConfiguration Bind(IConfiguration section, IEnumerable<string> claimed)
    {
        ArgumentNullException.ThrowIfNull(section);
        ArgumentNullException.ThrowIfNull(claimed);

        var options = new FathomConfiguration();
        // Strict: a key the graph does not have is a typo, and the framework's own switch refuses it naming
        // the key -- so `Objcets:` fails here rather than watching nothing. A section another part claimed is that
        // part's to bind (CONVENTIONS §2b), so the core binds the rest -- and holds that section as it was said, so the
        // object carries the whole configuration to every exit.
        FathomClaimedSection.Bind(section, options, claimed);

        // Checked here, not at the first poll. An unparseable endpoint or a variable with no OidPrefix is a
        // typo, and a typo should stop a deployment starting -- with the path to it -- rather than make one
        // device silently mute. In DI the same validator runs under ValidateOnStart.
        Microsoft.Extensions.Options.ValidateOptionsResult result =
            new FathomEnvironmentGraphValidator().Validate(null, options);

        return result.Failed
            ? throw new InvalidOperationException(
                FathomEnvironmentGraphValidator.Describe(result.Failures ?? [result.FailureMessage ?? "invalid"]))
            : options;
    }

    /// <summary>Build the tree a configuration section describes.</summary>
    /// <param name="section">The configuration root.</param>
    /// <param name="mib">How names resolve; the standard corpus by default.</param>
    /// <param name="channels">
    /// How a target becomes something readable. Defaults to a real <see cref="SnmpChannel"/> over
    /// <paramref name="exchange"/>; a test or a simulator substitutes here. Called once per target the tree
    /// composes, and the tree owns what it returns: the root disposes it when reconciliation drops the target and
    /// when the root itself is disposed, so return a fresh source per call, as a factory mints one.
    /// </param>
    /// <param name="exchange">The substrate the default channels sit on.</param>
    /// <param name="clock">The clock the tree polls by; the system clock by default.</param>
    /// <param name="loggers">Where the tree logs, each node under its own path; silent when <see langword="null"/>.</param>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "ownership transfers to the returned root, which disposes it; the analyzer cannot follow it through the channel factory")]
    public static FathomEnvironments Build(
        IConfiguration section,
        SnmpMib? mib = null,
        Func<SnmpTarget, ISnmpQueryable>? channels = null,
        ISnmpExchange? exchange = null,
        TimeProvider? clock = null,
        ILoggerFactory? loggers = null)
    {
        ArgumentNullException.ThrowIfNull(section);
        mib ??= SnmpMib.Default;

        // A substrate this method creates is one this method must see closed. A channel deliberately never
        // disposes the exchange beneath it -- one socket set serves every target -- so without an owner at
        // the root, `await using` on the root would release the tree and leak the sockets.
        ISnmpExchange? created = null;
        if (channels is null)
        {
            ISnmpExchange substrate = exchange ?? (created = new UdpSnmpExchange());
            var codec = new BerSnmpCodec();
            channels = target => new SnmpChannel(target, substrate, codec).WithMib(mib);
        }

        FathomEnvironments root = FathomEnvironmentComposition.Compose(Bind(section), mib, (target, _) => channels(target), clock, loggers, section);
        if (created is not null) root.Own(created);
        root.Follow(section);                                                              // the tree follows its configuration
        return root;
    }

    /// <summary>
    /// <b>The contract a configuration leaves by when it leaves for a reader, and it cannot carry a credential.</b>
    /// Two faces, because the configuration has two kinds of exit and one answer cannot serve both:
    /// <list type="bullet">
    /// <item><see cref="ToRedactedDictionary(FathomConfiguration)"/> / <see cref="ToRedactedJson"/> serialise through <b>this</b>
    /// contract and are what every exit to a <i>reader</i> takes — the HTTP <c>GET /configuration</c>, and
    /// <c>Export-FathomConfiguration</c> unless it is given <c>-IncludeSecret</c>.</item>
    /// <item><see cref="ToDictionary"/> / <see cref="ToJson"/> are raw, and are <b>composition currency</b>:
    /// <c>FathomContext.From</c> round-trips a graph through them, so redacting there would compose a tree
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
    private static readonly JsonSerializerOptions RedactingOptions = Redacting(static _ => Redaction);

    // One contract per registered redactor, so a context renders its secrets as its host's redactor does.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Redactor, JsonSerializerOptions> RedactingBy = [];

    private static JsonSerializerOptions Redacting(Func<string, string> mask) => new(FathomConfigurationJson.Default.Options)
    {
        TypeInfoResolver = JsonTypeInfoResolver.WithAddedModifier(FathomConfigurationJson.Default, info => RedactClassified(info, mask)),
    };

    // A field, not a property: the configuration binder walks every property of the type it binds, statics included.
    private static readonly JsonTypeInfo<FathomConfiguration> RedactedContract = Contract(RedactingOptions);

    // .NET 11 types the lookup; the LTS has only the Type overload and the cast.
    private static JsonTypeInfo<FathomConfiguration> Contract(JsonSerializerOptions options) =>
#if NET11_0_OR_GREATER
        options.GetTypeInfo<FathomConfiguration>();
#else
        (JsonTypeInfo<FathomConfiguration>)options.GetTypeInfo(typeof(FathomConfiguration));
#endif

    /// <summary>
    /// A secret as a redactor renders it — the registered one for <see cref="FathomTaxonomy.Secret"/> — or the
    /// marker when it renders nothing (the <see cref="ErasingRedactor"/> <c>AddFathom</c> registers erases), so a
    /// withheld value never reads as an absent one.
    /// </summary>
    /// <param name="value">The secret.</param>
    /// <param name="redactor">The redactor; the marker alone when <see langword="null"/>.</param>
    internal static string Mask(string value, Redactor? redactor)
        => redactor?.Redact(value) is { Length: > 0 } rendered ? rendered : Redaction;

    /// <summary>
    /// Whether a configuration key reads a secret: its own name is <c>[Secret]</c>-marked (<c>…:Community</c>,
    /// <c>…:AuthPassword</c>), or it is an entry of a marked map (<c>Agents:sim:Communities:10.0.0.0/8</c>).
    /// The marks are the options types' own, registered with <see cref="FathomSecrets"/> like every model's.
    /// </summary>
    /// <param name="key">The key, sections joined by <c>:</c>.</param>
    internal static bool IsSecretKey(string key)
    {
        RegisterMarks();
        string name = ConfigurationPath.GetSectionKey(key);
        string? parent = ConfigurationPath.GetParentPath(key);
        return FathomSecrets.IsSecret(name) || (parent is not null && FathomSecrets.IsSecret(ConfigurationPath.GetSectionKey(parent)));
    }

    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2026:RequiresUnreferencedCode",
        Justification = "Scans THIS assembly, whose [Secret]-marked properties are on the public options types the binder itself fills; nothing the scan needs can be trimmed away while they are bound.")]
    private static void RegisterMarks() => FathomSecrets.Register(typeof(FathomConfiguration).Assembly);

    /// <summary>
    /// <b>The configuration as it may leave the process</b> — the same tree as <see cref="ToDictionary"/> with every
    /// <c>[Secret]</c>-marked value withheld. This is what an HTTP response, a file export or a console render
    /// must use; <see cref="ToDictionary"/> and <see cref="ToJson"/> are the <em>internal</em> currency that
    /// composition, rebinding and round-trip equality depend on, and they keep the credentials because a
    /// configuration that cannot be rebound is not the same configuration.
    /// </summary>
    /// <param name="configuration">The options graph.</param>
    public static IReadOnlyDictionary<string, object?> ToRedactedDictionary(FathomConfiguration configuration)
        => Redacted(configuration, RedactedContract);

    /// <summary>
    /// The configuration as it may leave the process, every <c>[Secret]</c> value rendered by
    /// <paramref name="redactor"/> — the one a host's <see cref="IRedactorProvider"/> gives for
    /// <see cref="FathomTaxonomy.Secret"/> — or withheld as <c>***</c> where it renders nothing.
    /// </summary>
    /// <param name="configuration">The options graph.</param>
    /// <param name="redactor">The redactor for the secret classification.</param>
    public static IReadOnlyDictionary<string, object?> ToRedactedDictionary(FathomConfiguration configuration, Redactor redactor)
    {
        ArgumentNullException.ThrowIfNull(redactor);
        return Redacted(configuration, Contract(RedactingBy.GetValue(redactor, static by => Redacting(value => Mask(value, by)))));
    }

    private static IReadOnlyDictionary<string, object?> Redacted(FathomConfiguration configuration, JsonTypeInfo<FathomConfiguration> contract)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        JsonNode node = JsonSerializer.SerializeToNode(Origin(configuration), contract)
            ?? throw new InvalidOperationException("the configuration serialised to nothing");
        return (IReadOnlyDictionary<string, object?>)(Plain(node) ?? new Dictionary<string, object?>());
    }

    /// <summary>
    /// <b>The configuration as a reader may see it: the same graph, every <c>[Secret]</c> value rendered by the
    /// redactor.</b> What a context's <c>Options</c> is — so <c>Format-List</c>, <c>ConvertTo-Json</c> and every
    /// other view of it show <c>***</c> — while the graph it was made from stays the composition currency: a
    /// view handed back to <see cref="ToDictionary"/> or <see cref="ToJson"/> (an export with
    /// <c>-IncludeSecret</c>, a configuration piped into a new context) is read as the configuration it views. That
    /// call is the deliberate one, the configuration's own <c>Reveal()</c>.
    /// </summary>
    /// <param name="configuration">The options graph.</param>
    /// <param name="redactor">The redactor for the secret classification; the marker when <see langword="null"/>.</param>
    internal static FathomConfiguration ToRedactedView(FathomConfiguration configuration, Redactor? redactor)
    {
        IReadOnlyDictionary<string, object?> withheld = redactor is null ? ToRedactedDictionary(configuration) : ToRedactedDictionary(configuration, redactor);
        var view = new FathomConfiguration();
        // Unvalidated: a withheld key ("***" where hex was) is not a configuration to compose, only to read. The parts'
        // sections the configuration holds are held by the view too.
        FathomClaimedSection.Bind(ToConfiguration((System.Collections.IDictionary)withheld), view, Origin(configuration).Parts?.Select(part => part.Key) ?? []);
        Views.AddOrUpdate(view, new View(Origin(configuration), Shape(view)));
        return view;
    }

    // A redacted view, mapped to the graph it views and to its own shape when it was made; the table holds
    // nothing alive.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FathomConfiguration, View> Views = [];

    private sealed record View(FathomConfiguration Of, string Shape);

    private static string Shape(FathomConfiguration configuration) => JsonSerializer.Serialize(configuration, FathomConfigurationJson.Default.FathomConfiguration);

    // The graph a view views -- unless the view was edited since, when it is its own configuration: an edit is kept
    // and its withheld values stay withheld, rather than the edit being lost to the original.
    private static FathomConfiguration Origin(FathomConfiguration configuration)
        => Views.TryGetValue(configuration, out View? view) && view.Shape == Shape(configuration) ? view.Of : configuration;

    /// <summary>The redacted configuration as JSON — <see cref="ToRedactedDictionary(FathomConfiguration)"/>, written down.</summary>
    /// <param name="configuration">The options graph.</param>
    public static string ToRedactedJson(FathomConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return JsonSerializer.Serialize(Origin(configuration), RedactedContract);
    }

    /// <summary>
    /// Replaces the getter of every <c>[Secret]</c>-marked property, so the value never reaches the writer.
    /// </summary>
    /// <remarks>
    /// <see cref="SecretPosition.Value"/> returns <see langword="null"/>: the context sets
    /// <see cref="JsonIgnoreCondition.WhenWritingNull"/>, so the property leaves the configuration entirely rather
    /// than appearing as an empty string. <see cref="SecretPosition.Key"/> is the com2sec map, whose
    /// <em>keys</em> are community strings and whose values are group names — dropping the property would
    /// discard the groups too, so the keys are replaced and the shape is kept.
    /// </remarks>
    private static void RedactClassified(JsonTypeInfo info, Func<string, string> mask)
    {
        foreach (JsonPropertyInfo property in info.Properties)
        {
            // The parts' sections are held as said, so no type marks their secrets: a key is withheld by its name, as the
            // marks every model registers name them (IsSecretKey) -- a Password beneath Store is withheld as one beneath Security.
            if (property.IsExtensionData && property.Get is { } held)
            {
                property.Get = owner => held(owner) is Dictionary<string, JsonElement> parts
                    ? parts.ToDictionary(part => part.Key, part => Element(Withheld(JsonNode.Parse(part.Value.GetRawText()), part.Key, mask)), StringComparer.OrdinalIgnoreCase)
                    : null;
                continue;
            }

            if (property.AttributeProvider?.GetCustomAttributes(typeof(SecretAttribute), inherit: true)
                is not [SecretAttribute mark] || property.Get is not { } read) continue;

            // A withheld value is written as the marker, not dropped. Dropping it made "there is a community
            // here and you may not see it" indistinguishable from "no community is configured" — two facts an
            // operator reading GET /configuration has to be able to tell apart, and the one case where confusing
            // them is dangerous: a redacted configuration read back would inherit some other level's community and
            // poll with it, where the marker earns an authentication failure that names itself.
            //
            // A map whose values are the secrets (an agent's community per network) keeps its keys and withholds
            // each value: the getter must still hand the writer the property's own type, and a string where a
            // map was declared failed the cast for any configuration with an Agents section (M10).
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

    private static JsonElement Element(JsonNode? node)
    {
        using var parsed = JsonDocument.Parse(node?.ToJsonString() ?? "null");
        return parsed.RootElement.Clone();
    }

    // A part's section with every value a secret's name reads withheld, the rest copied as it is.
    private static JsonNode? Withheld(JsonNode? node, string? path, Func<string, string> mask) => node switch
    {
        JsonObject map => new JsonObject(map.Select(entry => KeyValuePair.Create(entry.Key, Withheld(entry.Value, path is null ? entry.Key : ConfigurationPath.Combine(path, entry.Key), mask)))),
        JsonArray list => new JsonArray([.. list.Select((item, index) => Withheld(item, ConfigurationPath.Combine(path ?? string.Empty, index.ToString(System.Globalization.CultureInfo.InvariantCulture)), mask))]),
        JsonValue value when path is not null && IsSecretKey(path) => JsonValue.Create(mask(value.ToString())),
        { } other => other.DeepClone(),
        null => null,
    };

    /// <summary>What a classified key is replaced by — a marker an operator reads as "withheld", not a value.</summary>
    private const string Redaction = "***";

    /// <summary>
    /// The configuration as the one form every other form is: a tree of dictionaries and lists of plain values —
    /// what a YAML or JSON file parses to, what a PowerShell hashtable is, what the configuration binder
    /// reads. A fluent chain, a file and a hashtable that describe the same environment give the same
    /// dictionary, which is the test of their being one and the same. Empty collections and unset words are
    /// left out, so the dictionary says only what the configuration said.
    /// </summary>
    /// <param name="configuration">The options graph.</param>
    public static IReadOnlyDictionary<string, object?> ToDictionary(FathomConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        JsonNode node = JsonSerializer.SerializeToNode(Origin(configuration), FathomConfigurationJson.Default.FathomConfiguration)
            ?? throw new InvalidOperationException("the configuration serialised to nothing");
        return (IReadOnlyDictionary<string, object?>)(Plain(node) ?? new Dictionary<string, object?>());
    }

    /// <summary>The configuration as JSON — the dictionary, written down.</summary>
    /// <param name="configuration">The options graph.</param>
    public static string ToJson(FathomConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return JsonSerializer.Serialize(Origin(configuration), FathomConfigurationJson.Default.FathomConfiguration);
    }

    /// <summary>
    /// A dictionary — a PowerShell hashtable, what a YAML or JSON parser produced, what <see cref="ToDictionary"/>
    /// gave — as the configuration the rest of the SDK binds, through <see cref="FathomConfigurationSource"/>: the
    /// configuration's own provider, the third sibling of the JSON and YAML ones, holding the tree live.
    /// </summary>
    /// <param name="configuration">The dictionary; nested dictionaries are sections, lists are indexed, everything else is a value.</param>
    public static IConfiguration ToConfiguration(System.Collections.IDictionary configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return new ConfigurationBuilder().Add(new FathomConfigurationSource(configuration)).Build();
    }

    /// <summary>Bind and validate a dictionary — a hashtable, a parsed file — the way <see cref="Bind(IConfiguration)"/> binds a section.</summary>
    /// <param name="configuration">The dictionary.</param>
    public static FathomConfiguration Bind(System.Collections.IDictionary configuration) => Bind(ToConfiguration(configuration));

    // A JSON tree as plain dictionaries, lists and values; nothing empty survives.
    internal static object? Plain(JsonNode? node) => node switch
    {
        JsonObject o => o.Select(p => (p.Key, Value: Plain(p.Value))).Where(p => p.Value is not null).ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase) is { Count: > 0 } d ? d : null,
        JsonArray a => a.Select(Plain).Where(v => v is not null).ToList() is { Count: > 0 } l ? l : null,
        JsonValue v => v.GetValueKind() switch
        {
            JsonValueKind.String => v.GetValue<string>(),
            // Boxed apiece: a conditional of long and double is a double, and gave every whole number back as one.
            JsonValueKind.Number => v.TryGetValue(out long whole) ? (object)whole : v.GetValue<double>(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null,
        },
        _ => null,
    };

    /// <summary>Every target the configuration declares, at whatever depth — without building the tree.</summary>
    /// <param name="section">The configuration root.</param>
    public static IEnumerable<SnmpTarget> Targets(IConfiguration section)
        => Targets(Bind(section));

    /// <summary>Every target a graph declares, at whatever depth, settled exactly as the tree settles them.</summary>
    /// <param name="options">The graph.</param>
    public static IEnumerable<SnmpTarget> Targets(FathomConfiguration options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return FathomEnvironmentComposition.Targets(options);
    }
}

/// <summary>
/// The configuration's JSON shape, generated: enums by name, nothing null, indented — the same at every export.
/// Public because the shape <i>is</i> the schema of the configuration: a shell derives its parameters from
/// <c>Default.FathomConfiguration.Properties</c> (one word per top-level key, typed as the key is), and a
/// schema exporter reads the same metadata — so nothing restates the keys.
/// </summary>
[JsonSourceGenerationOptions(
    WriteIndented = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(FathomConfiguration))]
[SuppressMessage("ApiDesign", "RS0041:Public members should not use oblivious types", Justification = "System.Text.Json's generator marks each JsonTypeInfo<T> property nullable-oblivious on purpose; the members are declared, with their ~, in PublicAPI.Unshipped.txt.")]
public sealed partial class FathomConfigurationJson : JsonSerializerContext
{
}
