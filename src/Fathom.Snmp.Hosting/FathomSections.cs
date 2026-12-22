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
        services.AddSingleton<IConfigureOptions<TOptions>>(provider => new ConfigureNamedOptions<TOptions>(Options.DefaultName, options => bind(Section(provider, name), options)));
        services.AddSingleton<IOptionsChangeTokenSource<TOptions>>(provider => new ConfigurationChangeTokenSource<TOptions>(Options.DefaultName, Section(provider, name)));
        return services.AddOptions<TOptions>();
    }

    // The part's section of the Fathom section the core reads: the one AddFathom registered by name, else the host's.
    private static IConfiguration Section(IServiceProvider provider, string name)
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
        => new BoundView(section, new HashSet<string>(claimed, StringComparer.OrdinalIgnoreCase));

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
    private sealed class Bound(IConfigurationSection section, Type? type) : IConfigurationSection
    {
        public string Key => section.Key;

        public string Path => section.Path;

        public string? Value
        {
            get => type == typeof(TimeSpan) || type == typeof(TimeSpan?) ? Duration(section)
                : type == typeof(AuthProtocol) || type == typeof(AuthProtocol?) ? Named<AuthProtocol>(section, AuthProtocol.TryParseName)
                : type == typeof(PrivProtocol) || type == typeof(PrivProtocol?) ? Named<PrivProtocol>(section, PrivProtocol.TryParseName)
                : type == typeof(SnmpVersion) || type == typeof(SnmpVersion?) ? OneOf(section, typeof(SnmpVersion), Spoken(section.Value))
                : type is not null && (Nullable.GetUnderlyingType(type) ?? type) is { IsEnum: true } names ? OneOf(section, names, section.Value)
                : section.Value;
            set => section.Value = value;
        }

        public string? this[string key]
        {
            get => GetSection(key).Value;
            set => section[key] = value;
        }

        public IEnumerable<IConfigurationSection> GetChildren() => section.GetChildren().Select(child => new Bound(child, Child(type, child.Key)));

        public IChangeToken GetReloadToken() => section.GetReloadToken();

        public IConfigurationSection GetSection(string key) => Beneath(section, type, key);

        /// <summary>The section a key names beneath <paramref name="from"/>, a segment at a time, so each carries its type.</summary>
        public static Bound Beneath(IConfiguration from, Type? type, string key)
        {
            foreach (string segment in key.Split(ConfigurationPath.KeyDelimiter)) type = Child(type, segment);
            return new Bound(from.GetSection(key), type);
        }

        /// <summary>The type of what a key holds beneath a value of <paramref name="type"/>: a property's, or an element's.</summary>
        public static Type? Child(Type? type, string key)
            => type is not null && FathomConfigurationJson.Default.Options.TryGetTypeInfo(type, out System.Text.Json.Serialization.Metadata.JsonTypeInfo? contract)
                ? contract.Kind switch
                {
                    System.Text.Json.Serialization.Metadata.JsonTypeInfoKind.Object
                        => contract.Properties.FirstOrDefault(property => string.Equals(property.Name, key, StringComparison.OrdinalIgnoreCase))?.PropertyType,
                    System.Text.Json.Serialization.Metadata.JsonTypeInfoKind.Dictionary or System.Text.Json.Serialization.Metadata.JsonTypeInfoKind.Enumerable
                        => contract.ElementType,
                    _ => null,
                }
                : null;

        // A USM protocol as an operator writes one -- snmpd.conf's SHA-256 and AES, or the enumeration's own names -- in the
        // text the binder reads. A name that is neither is left for the binder to refuse, naming the key.
        private delegate bool NameReader<T>(string? name, out T value);

        private static string? Named<T>(IConfigurationSection written, NameReader<T> read) where T : struct, Enum
            => read(written.Value, out T named) ? named.ToString() : OneOf(written, typeof(T), written.Value);

        // A version as snmpget's -v takes one: 1, 2c, 3.
        private static string? Spoken(string? version) => version?.Trim().ToUpperInvariant() switch
        {
            "1" => nameof(SnmpVersion.V1),
            "2C" => nameof(SnmpVersion.V2c),
            "3" => nameof(SnmpVersion.V3),
            _ => version,
        };

        // One of a few names, by its name. The binder takes any number for an enum, and names joined by commas, whether or not
        // it has such a value: `Version: 2` put a version that does not exist on the wire (beta BRK-004). A name that is
        // none of them is left for the binder to refuse, which names the key.
        private static string? OneOf(IConfigurationSection written, Type names, string? said)
            => said is { Length: > 0 } && (said.Contains(',', StringComparison.Ordinal) || System.Numerics.BigInteger.TryParse(said, out _))
                ? throw new InvalidOperationException($"{written.Path}: '{said}' is not one of {string.Join(", ", Enum.GetNames(names))}")
                : said;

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
