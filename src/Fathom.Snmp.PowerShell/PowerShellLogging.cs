// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using System.Management.Automation;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Fathom.PowerShell;

/// <summary>
/// One record the session's context logged — a rule that matched, an audit, the <c>log</c> sink, a poll that
/// failed — as a Fathom cmdlet hands it to the shell. It is the <c>MessageData</c> of an information record;
/// the warning, debug and verbose streams carry its <see cref="Message"/>. The shape of the framework's own
/// captured record (<c>FakeLogRecord</c>): level, event id, category, message, exception, structured state —
/// the state already redacted, because the context enables redaction before any provider sees a record.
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
/// <b>The shell as a logging provider.</b> A context's log is written on whatever thread polled, and a
/// PowerShell stream can only be written from the pipeline thread of the cmdlet that owns it — so this
/// provider does not write: it queues, on a bounded <see cref="Channel{T}"/>, and a Fathom cmdlet drains the
/// queue into its own streams (<see cref="PowerShellLog.WriteLog"/>): live while <c>Watch-SnmpValue</c> waits,
/// at the end of <c>Get-FathomContext</c>, <c>Set-FathomContext</c>, <c>Get-SnmpIdentity</c> and
/// <c>Find-SnmpDevice</c>. What is logged while nothing runs waits for the next of them, the most recent
/// <see cref="Capacity"/> records; older ones are dropped and counted, and the count is said.
/// </summary>
/// <remarks>
/// Named <c>PowerShell</c> for the configuration's provider words (<c>Logging: { Providers: { PowerShell: Debug } }</c>),
/// and filtered by the host's <see cref="LoggerFilterOptions"/>, which the configuration's <c>Logging</c> sections
/// write — so the default is Information and up, as in any host.
/// </remarks>
[ProviderAlias("PowerShell")]
internal sealed class PowerShellLoggerProvider : ILoggerProvider
{
    /// <summary>How many records wait for a cmdlet before the oldest is dropped.</summary>
    public const int Capacity = 1000;

    private readonly Channel<FathomLogRecord> _records;
    private readonly TimeProvider _clock;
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

    /// <inheritdoc/>
    public ILogger CreateLogger(string categoryName) => new ShellLogger(this, categoryName);

    /// <inheritdoc/>
    public void Dispose() => _records.Writer.TryComplete();

    private sealed class ShellLogger(PowerShellLoggerProvider provider, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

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

/// <summary>The shell's half of logging: the provider a context gets, and a cmdlet writing what it queued.</summary>
internal static class PowerShellLog
{
    /// <summary>
    /// What every context the module makes holds: the shell's logging provider — quiet, by default, for the
    /// records a cmdlet already reports as its own outcome. A read's wire (<c>Fathom.Snmp.Wire</c>: a retransmit,
    /// an error-status), its span (<c>Fathom.Reads</c>) and the resilience pipeline's telemetry (<c>Polly</c>)
    /// are the error record the cmdlet writes, said again; replayed by a later cmdlet they would be noise. The
    /// configuration's provider words are longer categories and so win: <c>Logging: { Providers: { PowerShell: Debug } }</c>
    /// turns them on.
    /// </summary>
    public static void Compose(IServiceCollection services)
    {
        // The session compiles its configuration's MIB text into types, as Import-SnmpMib does.
        services.AddSnmpMibCompiler();
        services.AddSingleton<PowerShellLoggerProvider>();
        services.AddSingleton<ILoggerProvider>(provider => provider.GetRequiredService<PowerShellLoggerProvider>());
        services.Configure<LoggerFilterOptions>(filters =>
        {
            foreach (string category in (string[])[FathomLogKind.Category(FathomLogKind.Wire, null), FathomLogKind.Category(FathomLogKind.Reads, null), "Polly"])
                filters.Rules.Add(new LoggerFilterRule(typeof(PowerShellLoggerProvider).FullName, category, LogLevel.None, null));
        });
    }

    /// <summary>The queue of the context's records, or <see langword="null"/> for a context the module did not make.</summary>
    public static PowerShellLoggerProvider? Of(FathomContext context) => context.Services.GetService<PowerShellLoggerProvider>();

    /// <summary>
    /// Write what the context logged to this cmdlet's streams: Warning, Error and Critical as warnings,
    /// Information as information records (tagged <c>Fathom</c> and the category), Debug as debug, Trace as verbose.
    /// Only from the cmdlet's pipeline thread.
    /// </summary>
    public static void WriteLog(this Cmdlet cmdlet, FathomContext context)
    {
        if (Of(context) is not { } log) return;
        if (log.TakeDropped() is > 0 and long dropped)
            cmdlet.WriteWarning($"{dropped} log record(s) were dropped: the context keeps the latest {PowerShellLoggerProvider.Capacity} until a Fathom cmdlet reports them");
        while (log.Records.TryRead(out FathomLogRecord? record))
        {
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
