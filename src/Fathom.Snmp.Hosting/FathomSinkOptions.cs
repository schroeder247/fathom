// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Fathom;

/// <summary>
/// <b>Where the data goes.</b> A sink is a kind registered in code (<c>AddFathomSink("store", …)</c>, the way
/// a logging provider is registered) and named in the config, the way <c>Logging: Providers</c> names one:
/// the data plane feeds a sink the samples of the watches that name it (<c>Watches: { down: { Sinks: [pager] } }</c>),
/// narrowed by its own <see cref="Where"/>, from the host's start — a sink no watch names receives nothing — and the
/// sink takes it from there — windows it, rates it, stores it, scores it — with the words
/// <see cref="Settings"/> gives it. Declared in the config, so the same config says what is collected and where it goes.
/// </summary>
[OptionsSection("sinks", FathomOptionsCardinality.Named, Order = 150)]
public sealed class FathomSinkOptions : IFathomNamedOptions
{
    /// <summary>Which registered kind: <c>log</c>, <c>file</c>, <c>webhook</c>, <c>store</c>, <c>spikes</c>, or one the host registered.</summary>
    [Required(AllowEmptyStrings = false, ErrorMessage = "a sink needs a Kind")]
    public string Kind { get; set; } = string.Empty;

    /// <summary>Which of the samples its watches send, in the plane's grammar (<c>Object.Name.StartsWith("if")</c>); all of them when unset.</summary>
    public string? Where { get; set; }

    /// <summary>
    /// How many samples may wait for the sink while it is busy: 1,048,576 when unset. A full buffer gives its oldest sample
    /// up to the newest, counted (<c>fathom.plane.dropped</c>) and logged (events 1032 and 1033), and the polls never wait.
    /// Raise it for a sink that must outlast a longer stall; each waiting sample is about 240 bytes, so the default is 250 MB when it is full.
    /// </summary>
    [Range(1, int.MaxValue)]
    public int? Buffer { get; set; }

    /// <summary>The kind's own words — <c>Level</c> for <c>log</c>, <c>Path</c> for <c>file</c>, <c>Url</c> for <c>webhook</c>, <c>Confidence</c> for <c>spikes</c>.</summary>
    public IDictionary<string, string> Settings { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// <b>Something the plane feeds.</b> One method: take the stream and run until it ends or the token stops
/// it. A sink that wants windows reads <c>samples.Windows(...)</c>; one that wants rates reads
/// <c>samples.Rates()</c>; one that stores reads as fast as it writes. The plane never knows which.
/// </summary>
public interface IFathomSink
{
    /// <summary>Take the stream, until it ends or the token stops it.</summary>
    /// <param name="samples">The samples the sink's <c>Where</c> admits, fully stamped.</param>
    /// <param name="cancellationToken">Stops the sink; what was taken stays taken.</param>
    Task RunAsync(IAsyncEnumerable<SnmpVariableSample> samples, CancellationToken cancellationToken);
}

/// <summary>What a sink type is called in a config — a fact about the type, so the type states it.</summary>
public interface IFathomSinkKind
{
    /// <summary>The kind a config names this sink by: <c>log</c>, <c>store</c>, <c>spikes</c>.</summary>
    static abstract string Kind { get; }
}

/// <summary>A registered sink kind: the alias a config names, and how a sink of it is made from its options.</summary>
/// <param name="Kind">The alias.</param>
/// <param name="Create">How to make one: the container, the sink's name in the config, and its options.</param>
public sealed record FathomSinkKind(string Kind, Func<IServiceProvider, string, FathomSinkOptions, IFathomSink> Create);

/// <summary>Registering sink kinds, and the built-in one.</summary>
public static class FathomSinkServiceCollectionExtensions
{
    /// <summary>
    /// Register a sink kind a config may name. The kind is the type's own word (<see cref="IFathomSinkKind.Kind"/>),
    /// and a sink of it is built by the container with its name and options handed in — a constructor taking
    /// <c>(string name, FathomSinkOptions options, …)</c> and whatever services it needs.
    /// </summary>
    /// <typeparam name="TSink">The sink type.</typeparam>
    /// <param name="services">The services.</param>
    public static IServiceCollection AddFathomSink<[System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicConstructors)] TSink>(this IServiceCollection services)
        where TSink : class, IFathomSink, IFathomSinkKind
        => services.AddFathomSink<TSink>((provider, name, options) => ActivatorUtilities.CreateInstance<TSink>(provider, name, options));

    /// <summary>Register a sink kind, made your own way.</summary>
    /// <typeparam name="TSink">The sink type; its <see cref="IFathomSinkKind.Kind"/> is the alias.</typeparam>
    /// <param name="services">The services.</param>
    /// <param name="create">How to make one: the container, the sink's name in the config, and its options.</param>
    public static IServiceCollection AddFathomSink<TSink>(this IServiceCollection services, Func<IServiceProvider, string, FathomSinkOptions, TSink> create) where TSink : class, IFathomSink, IFathomSinkKind
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(create);
        services.AddSnmpOptionsGraph();                                                       // a config naming a sink is validated like any other
        services.AddSingleton(new FathomSinkKind(TSink.Kind, (provider, name, options) => create(provider, name, options)));
        return services;
    }
}

/// <summary>The built-in <c>log</c> sink: every sample as a structured log entry, at the level <c>Settings: { Level }</c> names.</summary>
public sealed class FathomLogSink : IFathomSink, IFathomSinkKind
{
    private readonly ILogger _logger;
    private readonly LogLevel _level;

    /// <summary>Create the sink, as the container does from the config.</summary>
    /// <param name="name">The sink's name in the config — its logger's category.</param>
    /// <param name="options">Its options; <c>Settings: { Level }</c> is read.</param>
    /// <param name="loggers">Where to log; silent when the host has no logging.</param>
    public FathomLogSink(string name, FathomSinkOptions options, ILoggerFactory? loggers = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _logger = (loggers ?? Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance).CreateLogger(FathomLogKind.Category(FathomLogKind.Rules, name));
        _level = options.Settings.TryGetValue("Level", out string? level) && Enum.TryParse(level, ignoreCase: true, out LogLevel parsed) ? parsed : LogLevel.Information;
    }

    /// <inheritdoc/>
    public static string Kind => "log";

    /// <inheritdoc/>
    public async Task RunAsync(IAsyncEnumerable<SnmpVariableSample> samples, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(samples);
        // What the devices said; a failure is said where it happened -- 1006 for a tick, 1002 for a read -- never as "= NULL".
        await foreach (SnmpVariableSample sample in samples.WithCancellation(cancellationToken).ConfigureAwait(false))
            if (sample.Failure is null) FathomLog.Sample(_logger, _level, sample.Environment, sample.Scope, sample.Target, sample.Object.Name, sample.Value, sample.At);
    }
}
