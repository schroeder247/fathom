// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using System.Management.Automation;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Fathom.PowerShell;

/// <summary>
/// One record the session's config logged — a rule that matched, an audit, the <c>log</c> sink, a poll that
/// failed — as a Fathom cmdlet hands it to the shell. It is the <c>MessageData</c> of an information record;
/// the warning, debug and verbose streams carry its <see cref="Message"/>. The shape of the framework's own
/// captured record (<c>FakeLogRecord</c>): level, event id, category, message, exception, structured state —
/// the state already redacted, because the config enables redaction before any provider sees a record.
/// </summary>
/// <param name="Timestamp">When it was logged.</param>
/// <param name="Level">Its level.</param>
/// <param name="Id">Its event id: <c>1010</c> a rule, <c>1015</c> an audit, <c>1023</c> the <c>log</c> sink.</param>
/// <param name="Category">Its category: <c>Fathom.Rules.lab</c>, <c>Fathom.Polls.lab.dc-a.core-1</c>.</param>
/// <param name="Message">The message, formatted.</param>
/// <param name="Exception">The failure it reports, if any.</param>
/// <param name="StructuredState">Its properties, by name, as text; a <c>[Secret]</c> member is empty.</param>
public sealed record FathomLogRecord(
    DateTimeOffset Timestamp,
    LogLevel Level,
    EventId Id,
    string Category,
    string Message,
    Exception? Exception,
    IReadOnlyList<KeyValuePair<string, string?>> StructuredState)
{
    /// <summary>The message, and the failure's when there is one.</summary>
    public override string ToString() => Exception is null ? Message : $"{Message}: {Exception.Message}";
}

/// <summary>
/// <b>The shell as a logging provider.</b> A config's log is written on whatever thread polled, and a
/// PowerShell stream can only be written from the pipeline thread of the cmdlet that owns it — so this
/// provider does not write: it queues, on a bounded <see cref="Channel{T}"/>, and a Fathom cmdlet drains the
/// queue into its own streams (<see cref="PowerShellLog.WriteLog"/>): live while <c>Watch-SnmpValue</c> waits,
/// at the end of <c>Get-FathomConfig</c>, <c>Set-FathomConfig</c>, <c>Get-SnmpIdentity</c> and
/// <c>Find-SnmpDevice</c>. What is logged while nothing runs waits for the next of them, the most recent
/// <see cref="Capacity"/> records; older ones are dropped and counted, and the count is said.
/// </summary>
/// <remarks>
/// Named <c>PowerShell</c> for the config's provider words (<c>Logging: { Providers: { PowerShell: Debug } }</c>),
/// and filtered by the host's <see cref="LoggerFilterOptions"/>, which the config's <c>Logging</c> sections
/// write — so the default is Information and up, as in any host.
/// </remarks>
[ProviderAlias("PowerShell")]
internal sealed class PowerShellLoggerProvider : ILoggerProvider
{
    /// <summary>How many records wait for a cmdlet before the oldest is dropped.</summary>
    public const int Capacity = 1000;

    private readonly Channel<FathomLogRecord> _records;
    private readonly TimeProvider _clock;
    private readonly AsyncLocal<bool> _listening = new();
    private long _dropped;

    public PowerShellLoggerProvider(TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
        _records = Channel.CreateBounded<FathomLogRecord>(
            new BoundedChannelOptions(Capacity) { FullMode = BoundedChannelFullMode.DropOldest },
            _ => Interlocked.Increment(ref _dropped));
    }

    /// <summary>What waits for a cmdlet.</summary>
    public ChannelReader<FathomLogRecord> Records => _records.Reader;

    /// <summary>How many records were dropped since this was last asked, and reset.</summary>
    public long TakeDropped() => Interlocked.Exchange(ref _dropped, 0);

    /// <summary>
    /// <b>-Verbose opens the wire.</b> Until the scope is disposed, the records the shell is otherwise quiet about
    /// (<see cref="PowerShellLog.Quiet"/>: each request, retransmit and error-status of a read) are queued for the code
    /// that runs in it, and everything it starts: the scope is an <see cref="AsyncLocal{T}"/>, so a read the cmdlet
    /// started carries it to whatever thread the reply arrives on, and a poll on its own timer does not.
    /// </summary>
    public IDisposable Listen()
    {
        bool was = _listening.Value;
        _listening.Value = true;
        return new Listening(this, was);
    }

    private sealed class Listening(PowerShellLoggerProvider provider, bool was) : IDisposable
    {
        public void Dispose() => provider._listening.Value = was;
    }

    /// <inheritdoc/>
    public ILogger CreateLogger(string categoryName) => new ShellLogger(this, categoryName);

    /// <inheritdoc/>
    public void Dispose() => _records.Writer.TryComplete();

    private sealed class ShellLogger(PowerShellLoggerProvider provider, string category) : ILogger
    {
        private readonly bool _quiet = PowerShellLog.Quiet(category);

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None && (!_quiet || provider._listening.Value);

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            KeyValuePair<string, string?>[] properties = state is IReadOnlyList<KeyValuePair<string, object?>> pairs
                ? [.. pairs.Where(p => p.Key != "{OriginalFormat}").Select(p => new KeyValuePair<string, string?>(p.Key, Convert.ToString(p.Value, CultureInfo.InvariantCulture)))]
                : [];
            provider._records.Writer.TryWrite(new FathomLogRecord(provider._clock.GetUtcNow(), logLevel, eventId, category, formatter(state, exception), exception, properties));
        }
    }
}

/// <summary>The shell's half of logging: the provider a config gets, and a cmdlet writing what it queued.</summary>
internal static class PowerShellLog
{
    // A read's wire (a request, a retransmit, an error-status), its span and the resilience pipeline's telemetry.
    private static readonly string[] QuietCategories =
        [FathomLogKind.Category(FathomLogKind.Wire, null), FathomLogKind.Category(FathomLogKind.Reads, null), "Polly"];

    /// <summary>
    /// What every config the module makes holds: the shell's logging provider — quiet, unless a cmdlet runs with
    /// <c>-Verbose</c>, about the records a cmdlet already reports as its own outcome. A read's wire, its span and the
    /// resilience pipeline's telemetry (<see cref="Quiet"/>) are the error record the cmdlet writes, said again, and
    /// replayed by a later cmdlet they would be noise; asked for with <c>-Verbose</c> they are how a read went, and
    /// the cmdlet writes them as its verbose records (<see cref="PowerShellLoggerProvider.Listen"/>).
    /// </summary>
    public static void Compose(IServiceCollection services)
    {
        // The session compiles its config's MIB text into types, as Import-SnmpMib does.
        services.AddSnmpMibCompiler();
        // The session's own vaults, as Get-Secret reads them, are a place a config's secrets may be.
        services.AddFathomSecretStore(PowerShellSecretStore.Kind, PowerShellSecretStore.Add);
        // And the operating system's own, which Set-FathomSecret writes.
        services.AddFathomSystemSecrets();
        services.AddSingleton<PowerShellLoggerProvider>();
        services.AddSingleton<FathomHostEnding>();                                     // what the module ends with the config
        services.AddSingleton<ILoggerProvider>(provider => provider.GetRequiredService<PowerShellLoggerProvider>());
        // Every level reaches the provider for these, and the provider is what keeps them quiet outside -Verbose:
        // the host's filter is per category, and -Verbose is per invocation.
        services.Configure<LoggerFilterOptions>(filters =>
        {
            foreach (string category in QuietCategories)
                filters.Rules.Add(new LoggerFilterRule(typeof(PowerShellLoggerProvider).FullName, category, LogLevel.Trace, null));
        });
    }

    /// <summary>Whether <paramref name="category"/> is one the shell is quiet about unless <c>-Verbose</c> asks.</summary>
    /// <param name="category">The record's category.</param>
    public static bool Quiet(string category)
    {
        foreach (string prefix in QuietCategories)
            if (category.StartsWith(prefix, StringComparison.Ordinal) && (category.Length == prefix.Length || category[prefix.Length] == '.')) return true;
        return false;
    }

    /// <summary>The queue of the config's records, or <see langword="null"/> for a config the module did not make.</summary>
    public static PowerShellLoggerProvider? Of(FathomHost fathom) => fathom.Services.GetService<PowerShellLoggerProvider>();

    /// <summary>
    /// Write what the config logged to this cmdlet's streams: Warning, Error and Critical as warnings,
    /// Information as information records (tagged <c>Fathom</c> and the category), Debug as debug, Trace as verbose.
    /// Only from the cmdlet's pipeline thread.
    /// </summary>
    public static void WriteLog(this Cmdlet cmdlet, FathomHost fathom)
    {
        if (Of(fathom) is not { } log) return;
        if (log.TakeDropped() is > 0 and long dropped)
            cmdlet.WriteWarning($"{dropped} log record(s) were dropped: the config keeps the latest {PowerShellLoggerProvider.Capacity} until a Fathom cmdlet reports them");
        while (log.Records.TryRead(out FathomLogRecord? record))
        {
            // Asked for with -Verbose, a read's wire is how it went -- even its warnings, which the cmdlet's own
            // error record already says.
            if (Quiet(record.Category))
            {
                cmdlet.WriteVerbose(record.ToString());
                continue;
            }

            switch (record.Level)
            {
                case LogLevel.Critical or LogLevel.Error or LogLevel.Warning: cmdlet.WriteWarning(record.ToString()); break;
                case LogLevel.Information: cmdlet.WriteInformation(record, ["Fathom", record.Category]); break;
                case LogLevel.Debug: cmdlet.WriteDebug(record.ToString()); break;
                default: cmdlet.WriteVerbose(record.ToString()); break;
            }
        }
    }
}
