// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;

namespace Fathom;

/// <summary>
/// <b>The section of the one configuration an options type is</b>: <c>[FathomSection("Store")]</c> on the store's
/// options says they are <c>Fathom:Store</c>. The type declares it once, as the core's own options declare theirs with
/// <c>[OptionsSection]</c> (CONVENTIONS §2a), and <c>AddFathomSection</c> claims it.
/// </summary>
/// <param name="name">The section under <c>Fathom</c>: <c>Store</c>, <c>Directory</c>, <c>Silo</c>.</param>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class FathomSectionAttribute(string name) : Attribute
{
    /// <summary>The section under <c>Fathom</c>.</summary>
    public string Name { get; } = name;
}

/// <summary>
/// <b>A section of the one configuration that a part of Fathom beyond the core reads</b> (CONVENTIONS §2b): the store's
/// <c>Fathom:Store</c>, a directory's, the server's. A part claims its section where it is added and binds its own
/// options from it — the way .NET configures any library it hosts, the options pattern — and the core binds the rest of
/// <c>Fathom</c> strictly, so one file says both and a typo on either side is refused naming the key.
/// </summary>
public static class FathomSectionServiceCollectionExtensions
{
    /// <summary>
    /// <b>Claim the section <typeparamref name="TOptions"/> declares</b> (<see cref="FathomSectionAttribute"/>): bound
    /// from the same <c>Fathom</c> section the core binds — a host's, a context's, a file's — followed as it reloads, and
    /// left out of the core's own strict binding.
    /// </summary>
    /// <remarks>
    /// The owner binds its own type in <paramref name="bind"/> — <c>(section, options) =&gt; section.Bind(options,
    /// binder =&gt; binder.ErrorOnUnknownConfiguration = true)</c> — because binding is generated at the call that names
    /// the type, and only the owner's call does; the core supplies where the section is, the claim, and the reload. The
    /// section it is handed reads as the core's own do: a duration with its unit (<c>10s</c>, <c>2m</c>), a USM protocol
    /// by net-snmp's name, and a bare number for a duration refused with its key. The
    /// returned builder is the framework's, for what the owner adds: <c>ValidateOnStart()</c>, a validator, a default.
    /// </remarks>
    /// <typeparam name="TOptions">The owner's options, marked with the section they are.</typeparam>
    /// <param name="services">The collection.</param>
    /// <param name="bind">Binds the owner's options from its section.</param>
    /// <exception cref="InvalidOperationException">
    /// <typeparamref name="TOptions"/> declares no section, or one of the core's, or one another owner claimed.
    /// </exception>
    public static OptionsBuilder<TOptions> AddFathomSection<TOptions>(this IServiceCollection services, Action<IConfiguration, TOptions> bind)
        where TOptions : class
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(bind);

        string name = (typeof(TOptions).GetCustomAttributes(typeof(FathomSectionAttribute), inherit: false).SingleOrDefault() as FathomSectionAttribute)?.Name
            ?? throw new InvalidOperationException($"{typeof(TOptions).Name} declares no section: mark it [FathomSection(\"Name\")] with the section under Fathom it is");

        if (typeof(FathomConfiguration).GetProperties().FirstOrDefault(property => property.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } core)
            throw new InvalidOperationException($"{typeof(TOptions).Name} declares Fathom:{core.Name}, the core's own section; a part beyond the core claims a name of its own");

        if (FathomClaimedSection.In(services).FirstOrDefault(claim => claim.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } claimed)
        {
            if (claimed.Owner != typeof(TOptions))
                throw new InvalidOperationException($"Fathom:{claimed.Name} is claimed by {claimed.Owner.Name}, so {typeof(TOptions).Name} cannot claim it too: one section has one owner");
            return services.AddOptions<TOptions>();                                       // the same owner added twice: one claim
        }

        services.AddSingleton(new FathomClaimedSection(name, typeof(TOptions)));
        services.AddSingleton<IConfigureOptions<TOptions>>(provider => new ConfigureNamedOptions<TOptions>(Options.DefaultName, options => bind(FathomClaimedSection.Typed(Section(provider, name), typeof(TOptions)), options)));
        services.AddSingleton<IOptionsChangeTokenSource<TOptions>>(provider => new ConfigurationChangeTokenSource<TOptions>(Options.DefaultName, Section(provider, name)));
        return services.AddOptions<TOptions>();
    }

    // The part's section of the Fathom section the core reads: the one AddFathom registered by name, else the host's.
    private static IConfigurationSection Section(IServiceProvider provider, string name)
    {
        IConfiguration fathom = provider.GetKeyedService<IConfiguration>(FathomConfiguration.Section)
            ?? (IConfiguration?)provider.GetService<IConfiguration>()?.GetSection(FathomConfiguration.Section)
            ?? new ConfigurationBuilder().Build();
        return fathom.GetSection(name);
    }
}

/// <summary>One part's claim on a section of <c>Fathom</c>: its name, and whose options it binds.</summary>
/// <param name="Name">The section under <c>Fathom</c>.</param>
/// <param name="Owner">The options type bound from it.</param>
internal sealed record FathomClaimedSection(string Name, Type Owner)
{
    /// <summary>The claims a collection holds — read from its descriptors, so before any provider is built.</summary>
    public static IEnumerable<FathomClaimedSection> In(IServiceCollection services)
        => services.Where(descriptor => descriptor.ServiceType == typeof(FathomClaimedSection))
            .Select(descriptor => (FathomClaimedSection)descriptor.ImplementationInstance!);

    /// <summary>
    /// The <c>Fathom</c> section as the core binds it: every child but the claimed ones, and every duration read as an
    /// operator writes one. The framework's strict binder refuses a child the graph has no property for, so a claimed
    /// section left in would be refused as a typo; and it reads a duration with <see cref="TimeSpan.Parse(string)"/>,
    /// to which <c>Timeout: 5</c> is five days and <c>30s</c> is nothing at all. A minimal view over
    /// <see cref="IConfiguration"/>, because the framework has neither a filtered configuration nor a converter a
    /// library may register for a type it does not own.
    /// </summary>
    /// <remarks>
    /// Which keys are durations is read from the graph's own generated contract (<see cref="FathomConfigurationJson"/>),
    /// walked beside the configuration as it is bound, so no list of them exists to fall behind the graph.
    /// </remarks>
    public static IConfiguration Unclaimed(IConfiguration section, IEnumerable<string> claimed)
        => new BoundView(section, new HashSet<string>(claimed.Concat(Known.Keys), StringComparer.OrdinalIgnoreCase));

    /// <summary>
    /// The sections Fathom's own packages claim, each with the call that claims it. A process that has not added the
    /// package — the command line, the shell, a host that does not keep history — reads a file that holds the section
    /// without refusing it, so one file serves a service and the tools beside it, and says the section is not checked
    /// there (<see cref="Unchecked"/>). Any other section no part of the process claims is still refused as the typo it
    /// may be.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> Known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["Store"] = "Fathom.Snmp.Store's AddFathomStore",
        ["AgentX"] = "Fathom.Snmp.AgentX's AddSnmpAgentX",
    };

    /// <summary>The known sections <paramref name="section"/> holds that nothing in this process claimed, each with the package that reads it.</summary>
    public static IEnumerable<(string Section, string Package)> Unchecked(IConfiguration section, IEnumerable<string> claimed)
    {
        var claims = new HashSet<string>(claimed, StringComparer.OrdinalIgnoreCase);
        foreach (IConfigurationSection child in section.GetChildren())
            if (Known.TryGetValue(child.Key, out string? package) && !claims.Contains(child.Key)) yield return (child.Key, package);
    }

    /// <summary>
    /// Bind the core's part of <paramref name="section"/>, strictly, and note each known section it holds that nothing in
    /// this process claimed, for the tree to say when it composes (event 1037). Noted rather than logged here: the host's
    /// logging is filtered by this very configuration, so it cannot be asked for while the configuration is being bound.
    /// </summary>
    public static void Bind(IConfiguration section, FathomConfiguration graph, IEnumerable<string> claimed, FathomUncheckedSections noted)
    {
        string[] claims = [.. claimed];
        Bind(section, graph, claims);
        noted.Note(Unchecked(section, claims));
    }

    /// <summary>
    /// Bind the core's part of <paramref name="section"/> strictly, and hold each section a part reads (claimed here, or one
    /// of <see cref="Known"/>) on the graph as it was said (<see cref="FathomConfiguration.Parts"/>), so the one object
    /// carries the whole configuration. A section held replaces the one the graph held by that name, and leaves the others,
    /// as a second bind over the same graph layers.
    /// </summary>
    public static void Bind(IConfiguration section, FathomConfiguration graph, IEnumerable<string> claimed)
    {
        var claims = new HashSet<string>(claimed.Concat(Known.Keys), StringComparer.OrdinalIgnoreCase);
        new BoundView(section, claims).Bind(graph, binder => binder.ErrorOnUnknownConfiguration = true);
        foreach (IConfigurationSection part in section.GetChildren().Where(child => claims.Contains(child.Key)))
            Hold(graph, part.Key, Said(part));
    }

    /// <summary>Hold a part's section on the graph, or let it go when it says nothing.</summary>
    public static void Hold(FathomConfiguration graph, string name, System.Text.Json.Nodes.JsonNode? said)
    {
        graph.Parts?.Remove(name);                                                        // by any case: the map ignores it
        if (said is not null)
        {
            using var parsed = System.Text.Json.JsonDocument.Parse(said.ToJsonString());
            (graph.Parts ??= new Dictionary<string, System.Text.Json.JsonElement>(StringComparer.OrdinalIgnoreCase))[name] = parsed.RootElement.Clone();
        }
        else if (graph.Parts is { Count: 0 })
        {
            graph.Parts = null;
        }
    }

    /// <summary>
    /// A section as a JSON tree, as it was said: a list where its keys are 0, 1, 2; a map otherwise; and a value as text,
    /// except a whole number, a decimal and true or false, which are held as what they read as, so a file and a fluent
    /// chain that say the same section hold the same tree. Nothing for a section that says nothing.
    /// </summary>
    public static System.Text.Json.Nodes.JsonNode? Said(IConfiguration section)
    {
        IConfigurationSection[] children = [.. section.GetChildren()];
        if (children.Length == 0) return (section as IConfigurationSection)?.Value is { } value ? Plain(value) : null;
        if (children.Select((child, index) => child.Key == index.ToString(System.Globalization.CultureInfo.InvariantCulture)).All(indexed => indexed))
        {
            System.Text.Json.Nodes.JsonNode?[] items = [.. children.Select(Said).Where(item => item is not null)];
            return items.Length == 0 ? null : new System.Text.Json.Nodes.JsonArray(items);
        }

        var map = new System.Text.Json.Nodes.JsonObject();
        foreach (IConfigurationSection child in children)
            if (Said(child) is { } said) map[child.Key] = said;
        return map.Count == 0 ? null : map;
    }

    // A value as text, or as the number or truth it reads as when it reads back as the very same text.
    private static System.Text.Json.Nodes.JsonValue Plain(string text)
    {
        System.Globalization.CultureInfo invariant = System.Globalization.CultureInfo.InvariantCulture;
        if (long.TryParse(text, System.Globalization.NumberStyles.AllowLeadingSign, invariant, out long whole) && whole.ToString(invariant) == text)
            return System.Text.Json.Nodes.JsonValue.Create(whole);
        if (double.TryParse(text, System.Globalization.NumberStyles.Float, invariant, out double real) && double.IsFinite(real) && real.ToString(invariant) == text)
            return System.Text.Json.Nodes.JsonValue.Create(real);
        if (bool.TryParse(text, out bool truth) && (text == "true" || text == "false" || text == bool.TrueString || text == bool.FalseString))
            return System.Text.Json.Nodes.JsonValue.Create(truth);
        return System.Text.Json.Nodes.JsonValue.Create(text);
    }

    /// <summary>
    /// A claimed section as its owner binds it: every duration read as an operator writes one, every USM protocol by
    /// net-snmp's name, as the core's own sections are. Which keys are durations is read from the owner's options type,
    /// a property at a time as the configuration is walked.
    /// </summary>
    public static IConfigurationSection Typed(IConfigurationSection section, Type options) => new Bound(section, options, Reflected);

    // The type of what a key holds beneath a value of the owner's type: a property's, a list's element, a map's value.
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "an owner's options are bound by the configuration binder's generated code, which keeps every property it binds; a property it does not keep is one it does not bind, and has no value to read")]
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "as above: the properties read here are the ones the owner's generated binder keeps")]
    private static Type? Reflected(Type? type, string key)
    {
        if (type is null) return null;
        Type held = Nullable.GetUnderlyingType(type) ?? type;
        if (held == typeof(string)) return null;
        if (held.IsArray) return held.GetElementType();
        if (held.IsGenericType && typeof(System.Collections.IEnumerable).IsAssignableFrom(held)) return held.GetGenericArguments()[^1];
        return held.GetProperty(key, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.IgnoreCase)?.PropertyType;
    }

    private sealed class BoundView(IConfiguration section, HashSet<string> claimed) : IConfiguration
    {
        public string? this[string key]
        {
            get => GetSection(key).Value;
            set => section[key] = value;
        }

        public IEnumerable<IConfigurationSection> GetChildren()
            => section.GetChildren().Where(child => !claimed.Contains(child.Key)).Select(child => new Bound(child, Bound.Child(typeof(FathomConfiguration), child.Key)));

        public IChangeToken GetReloadToken() => section.GetReloadToken();

        public IConfigurationSection GetSection(string key) => Bound.Beneath(section, typeof(FathomConfiguration), key);
    }

    // One section of the graph, with the type the graph gives it: a duration where that type is a TimeSpan.
    private sealed class Bound(IConfigurationSection section, Type? type, Func<Type?, string, Type?>? child = null) : IConfigurationSection
    {
        private readonly Func<Type?, string, Type?> _child = child ?? Child;

        public string Key => section.Key;

        public string Path => section.Path;

        public string? Value
        {
            get => type == typeof(TimeSpan) || type == typeof(TimeSpan?) ? Duration(section)
                : type == typeof(AuthProtocol) || type == typeof(AuthProtocol?) ? Named<AuthProtocol>(section, AuthProtocol.TryParseName)
                : type == typeof(PrivProtocol) || type == typeof(PrivProtocol?) ? Named<PrivProtocol>(section, PrivProtocol.TryParseName)
                : section.Value;
            set => section.Value = value;
        }

        public string? this[string key]
        {
            get => GetSection(key).Value;
            set => section[key] = value;
        }

        public IEnumerable<IConfigurationSection> GetChildren() => section.GetChildren().Select(beneath => new Bound(beneath, _child(type, beneath.Key), _child));

        public IChangeToken GetReloadToken() => section.GetReloadToken();

        public IConfigurationSection GetSection(string key) => Beneath(section, type, key, _child);

        /// <summary>The section a key names beneath <paramref name="from"/>, a segment at a time, so each carries its type.</summary>
        public static Bound Beneath(IConfiguration from, Type? type, string key, Func<Type?, string, Type?>? child = null)
        {
            child ??= Child;
            foreach (string segment in key.Split(ConfigurationPath.KeyDelimiter)) type = child(type, segment);
            return new Bound(from.GetSection(key), type, child);
        }

        /// <summary>The type of what a key holds beneath a value of <paramref name="type"/>: a property's, or an element's.</summary>
        public static Type? Child(Type? type, string key)
            => type is not null && FathomConfigurationJson.Default.Options.TryGetTypeInfo(type, out System.Text.Json.Serialization.Metadata.JsonTypeInfo? contract)
                ? contract.Kind switch
                {
                    System.Text.Json.Serialization.Metadata.JsonTypeInfoKind.Object
                        => contract.Properties.FirstOrDefault(property => !property.IsExtensionData && string.Equals(property.Name, key, StringComparison.OrdinalIgnoreCase))?.PropertyType,
                    System.Text.Json.Serialization.Metadata.JsonTypeInfoKind.Dictionary or System.Text.Json.Serialization.Metadata.JsonTypeInfoKind.Enumerable
                        => contract.ElementType,
                    _ => null,
                }
                : null;

        // A USM protocol as an operator writes one -- snmpd.conf's SHA-256 and AES, or the enumeration's own names -- in the
        // text the binder reads. A name that is neither is left for the binder to refuse, naming the key.
        private delegate bool NameReader<T>(string? name, out T value);

        private static string? Named<T>(IConfigurationSection written, NameReader<T> read) where T : struct, Enum
            => read(written.Value, out T named) ? named.ToString() : written.Value;

        // A duration as an operator writes one, in the text the binder reads. A number with no unit is refused here,
        // with its key: the binder would take `5` as five days, which is never what was written, and guessing seconds
        // instead would make a file and the framework's own documentation disagree without a word. Zero is zero in
        // every unit. Anything else is left for the binder to refuse, which names the key too.
        private static string? Duration(IConfigurationSection written)
        {
            if (written.Value is not { Length: > 0 } text) return written.Value;
            if (FathomDuration.TryParse(text) is { } duration) return duration.ToString("c", System.Globalization.CultureInfo.InvariantCulture);
            return double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double number) && number != 0
                ? throw new InvalidOperationException(
                    $"{written.Path}: '{text}' is a number with no unit. Write {text}s for seconds (or a unit of its own: 500ms, 5m, 1h, 2d), or a time span such as 00:00:05; a bare number would be read as {text} days.")
                : text;
        }
    }
}

/// <summary>
/// The sections of Fathom's own packages the configuration holds and this process does not read, noted as the
/// configuration is bound and said once by the tree when it composes (event 1037).
/// </summary>
internal sealed class FathomUncheckedSections
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _noted = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _said = new(StringComparer.OrdinalIgnoreCase);
    private readonly System.Threading.Lock _gate = new();

    public void Note(IEnumerable<(string Section, string Package)> sections)
    {
        foreach ((string section, string package) in sections) _noted[section] = package;
    }

    /// <summary>Say each noted section not said before.</summary>
    public void Say(Microsoft.Extensions.Logging.ILogger log)
    {
        using System.Threading.Lock.Scope held = _gate.EnterScope();
        foreach ((string section, string package) in _noted.OrderBy(noted => noted.Key, StringComparer.Ordinal))
            if (_said.Add(section)) FathomLog.SectionUnchecked(log, section, package);
    }
}
