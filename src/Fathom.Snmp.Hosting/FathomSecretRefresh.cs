// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Threading.Channels;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;

namespace Fathom;

/// <summary>
/// A secret that changed in its store changes the configuration as an edit to the file does: the options are made again,
/// and everything following them compares what it was made from, the secret included, and makes again what differs.
/// </summary>
internal sealed class FathomSecretChanges : IOptionsChangeTokenSource<FathomConfiguration>
{
    private ConfigurationReloadToken _token = new();

    /// <inheritdoc/>
    public string Name => Options.DefaultName;

    /// <inheritdoc/>
    public IChangeToken GetChangeToken() => Volatile.Read(ref _token);

    /// <summary>Say that a secret changed.</summary>
    public void Announce() => Interlocked.Exchange(ref _token, new ConfigurationReloadToken()).OnReload();
}

/// <summary>
/// <b>Secrets are read again while the host runs</b>, each store on the <c>Refresh</c> it declares. A secret that changed
/// reaches the targets, users, agents and sinks made from it and no others; one that can no longer be read stays as it was
/// last read, said once (1052) and shown by the health check until its store answers again (1053).
/// </summary>
internal sealed class FathomSecretRefresh(
    IOptionsMonitor<FathomConfiguration> options,
    FathomSecretStores stores,
    IEnumerable<IOptionsChangeTokenSource<FathomConfiguration>> changes,
    TimeProvider clock,
    ILoggerFactory? loggers = null) : BackgroundService
{
    // The timer underneath holds at most some 49 days; a longer wait is taken in pieces.
    private static readonly TimeSpan LongestWait = TimeSpan.FromDays(1);

    private readonly ILogger _log = loggers?.CreateLogger("Fathom.Configuration") ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
    private readonly FathomSecretChanges _changes = changes.OfType<FathomSecretChanges>().Single();

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // One pending "the configuration changed" is as good as many.
        var changed = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
        using IDisposable? following = options.OnChange(_ => changed.Writer.TryWrite(true));
        var due = new Dictionary<FathomSecretStores.Opened, DateTimeOffset>();
        while (!stoppingToken.IsCancellationRequested)
        {
            TimeSpan? wait = Pass(due);
            using CancellationTokenSource? elapsed = wait is { } time ? new CancellationTokenSource(time, clock) : null;
            using var waiting = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, elapsed?.Token ?? CancellationToken.None);
            try { await changed.Reader.ReadAsync(waiting.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { /* a store is due, or the host is going: the loop asks. Thrown on, it is a critical log line when a host is disposed without being stopped */ }
        }
    }

    // Refresh the stores that are due, forget those no longer declared, and say how long until the next is.
    private TimeSpan? Pass(Dictionary<FathomSecretStores.Opened, DateTimeOffset> due)
    {
        FathomConfiguration configuration;
        // A changed configuration that does not bind or validate is said (1027) by what follows it; the next change is
        // waited for. A value the binder cannot convert ('banana' for an interval) throws InvalidOperationException, not
        // OptionsValidationException, and must not end the host either.
        try { configuration = options.CurrentValue; }
        catch (Exception refused) when (refused is OptionsValidationException or InvalidOperationException) { return null; }

        ILookup<string, string> keys = FathomSecretWords.In(configuration).Where(static said => FathomSecretReference.Is(said.Word))
            .Select(static said => FathomSecretReference.Parse(said.Word))
            .ToLookup(static reference => reference.Store, static reference => reference.Key, StringComparer.OrdinalIgnoreCase);
        var declared = configuration.Secrets.Where(store => keys.Contains(store.Key))
            .Select(store => (Store: stores.Of(store.Key, store.Value), store.Value.Refresh, Keys: keys[store.Key].ToHashSet(StringComparer.OrdinalIgnoreCase))).ToList();
        stores.Keep(declared.Select(static one => one.Store));
        foreach (FathomSecretStores.Opened gone in due.Keys.Except(declared.Where(static one => one.Refresh is not null).Select(static one => one.Store)).ToList()) due.Remove(gone);

        bool rotated = false;
        DateTimeOffset now = clock.GetUtcNow();
        foreach ((FathomSecretStores.Opened store, TimeSpan? refresh, HashSet<string> wanted) in declared)
        {
            if (refresh is not { } every)
            {
                store.Stale = null;                                                       // no longer asked again, so nothing is overdue
                continue;
            }

            // First seen, or its Refresh shortened: due one interval from now, the values having just been read.
            if (!due.TryGetValue(store, out DateTimeOffset at) || at > now + every) due[store] = at = now + every;
            if (at > now) continue;
            rotated |= Refreshed(store, wanted);
            due[store] = clock.GetUtcNow() + every;
        }

        if (rotated)
        {
            // What follows the options runs on this thread, and one of them failing is its own to say: the secrets were
            // taken, and the next refresh is due whatever became of this one.
            try { _changes.Announce(); }
            catch (Exception refused) when (refused is AggregateException or OptionsValidationException) { FathomLog.ConfigurationChangeRefused(_log, refused.Message); }
        }

        if (due.Count == 0) return null;
        TimeSpan until = due.Values.Min() - clock.GetUtcNow();
        return until <= TimeSpan.Zero ? TimeSpan.Zero : until < LongestWait ? until : LongestWait;
    }

    private bool Refreshed(FathomSecretStores.Opened store, IReadOnlyCollection<string> keys)
    {
        string? before = store.Stale;
        int rotated = store.Refresh(keys);
        if (store.Stale is { } reason)
        {
            if (reason != before) FathomLog.SecretsStale(_log, store.Name, store.Kind, reason);
        }
        else if (before is not null) FathomLog.SecretsReadAgain(_log, store.Name, store.Kind);
        if (rotated > 0) FathomLog.SecretsRotated(_log, rotated, store.Name, store.Kind);
        return rotated > 0;
    }
}
