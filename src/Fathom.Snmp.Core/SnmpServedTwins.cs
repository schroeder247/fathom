// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections;
using System.Collections.Concurrent;
using System.Net;
using Fathom.Snmp;
using Microsoft.Extensions.Logging;

namespace Fathom;

/// <summary>
/// <b>A stream served: one twin per target, each on its own socket.</b> What
/// <see cref="SnmpServe.Serve(IAsyncEnumerable{SnmpVariableSample}, Func{string, IPEndPoint}?, string?, SnmpMib?, ISnmpCodec?, ILogger?)"/>
/// returns. A target's twin is bound the first time the stream mentions it and fed for as long as the stream
/// runs; disposing stops the feed and closes every socket. Over the plane it is the proxy farm — managers
/// read the twins, each device sees one poll. Over a replay it is the network as it was. A twin is known by its
/// target's name; where two targets have one name, the first the stream mentions has it and the other is known by its
/// path (<c>globex/core-1</c>), so one device's values are never served as another's.
/// </summary>
public sealed class SnmpServedTwins : IReadOnlyCollection<SnmpTwin>, IAsyncDisposable
{
    private readonly ConcurrentDictionary<string, Lazy<(SnmpTwin Twin, ISnmpListener Listener)>> _served = new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<string, IPEndPoint> _bind;
    private readonly string? _community;
    private readonly SnmpMib _mib;
    private readonly ISnmpCodec? _codec;
    private readonly ILogger? _logger;
    private readonly ConcurrentDictionary<string, TaskCompletionSource<SnmpTwin>> _waiting = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _feeding;
    private int _disposed;

    internal SnmpServedTwins(
        IAsyncEnumerable<SnmpVariableSample> samples, Func<string, IPEndPoint> bind, string? community, SnmpMib mib, ISnmpCodec? codec, ILogger? logger)
    {
        _bind = bind;
        _community = community;
        _mib = mib;
        _codec = codec;
        _logger = logger;
        _feeding = Task.Run(() => FeedAsync(samples, _stop.Token));
    }

    /// <summary>How many targets are served so far.</summary>
    public int Count => _served.Values.Count(lazy => lazy.IsValueCreated);

    /// <summary>The twin serving that target.</summary>
    /// <param name="target">The target's name.</param>
    /// <exception cref="KeyNotFoundException">The stream has not mentioned that target.</exception>
    public SnmpTwin this[string target]
        => TryGet(target, out SnmpTwin? twin) ? twin : throw new KeyNotFoundException($"no twin is served for '{target}'");

    /// <summary>The twin serving that target, if the stream has mentioned it.</summary>
    /// <param name="target">The target's name.</param>
    /// <param name="twin">The twin.</param>
    public bool TryGet(string target, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out SnmpTwin? twin)
    {
        if (_served.TryGetValue(target, out Lazy<(SnmpTwin Twin, ISnmpListener Listener)>? lazy) && lazy.IsValueCreated)
        {
            twin = lazy.Value.Twin;
            return true;
        }

        twin = null;
        return false;
    }

    /// <summary>
    /// The twin serving that target, once there is one: a twin is bound when its target first reports, so this is
    /// what a caller awaits instead of polling <see cref="Count"/>. Faulted with <see cref="ObjectDisposedException"/>
    /// if the twins are disposed first.
    /// </summary>
    /// <param name="target">The target's name.</param>
    /// <param name="cancellationToken">Stops the wait, not the twins.</param>
    public Task<SnmpTwin> WhenServedAsync(string target, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        TaskCompletionSource<SnmpTwin> served = _waiting.GetOrAdd(target, static _ => new(TaskCreationOptions.RunContinuationsAsynchronously));
        // After registering, so a twin bound between the two is seen by one side or the other.
        if (TryGet(target, out SnmpTwin? twin)) served.TrySetResult(twin);
        else if (Volatile.Read(ref _disposed) != 0) served.TrySetException(new ObjectDisposedException(nameof(SnmpServedTwins)));
        return served.Task.WaitAsync(cancellationToken);
    }

    /// <summary>Where each target's twin answers, by target name.</summary>
    public IReadOnlyDictionary<string, IPEndPoint> EndPoints
        => _served.Where(entry => entry.Value.IsValueCreated).ToDictionary(entry => entry.Key, entry => entry.Value.Value.Listener.EndPoint, StringComparer.OrdinalIgnoreCase);

    /// <inheritdoc/>
    public IEnumerator<SnmpTwin> GetEnumerator()
        => _served.Values.Where(lazy => lazy.IsValueCreated).Select(lazy => lazy.Value.Twin).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    // Which target a name is: the first the stream mentioned by it. Another target of the same name is served under its
    // path, so the two never answer as one.
    private readonly Dictionary<string, (string? Environment, string? Scope)> _whose = new(StringComparer.OrdinalIgnoreCase);

    private string NameOf(SnmpVariableSample sample, string name)
    {
        (string? Environment, string? Scope) from = (sample.Environment, sample.Scope);
        if (_whose.TryAdd(name, from) || _whose[name] == from) return name;
        return string.Join('/', new[] { sample.Environment, sample.Scope, name }.OfType<string>());
    }

    private async Task FeedAsync(IAsyncEnumerable<SnmpVariableSample> samples, CancellationToken stop)
    {
        try
        {
            await foreach (SnmpVariableSample sample in samples.WithCancellation(stop).ConfigureAwait(false))
            {
                if (sample.Target is not { } target) continue;                      // a twin is a target's; a nameless sample has none
                if (sample.Failure is not null) continue;                          // nothing to serve, and no socket bound for a target heard only failing
                string name = NameOf(sample, target);
                // Lazy, because binding a socket must happen once per name however the feed races.
                (SnmpTwin twin, _) = _served.GetOrAdd(name, key => new Lazy<(SnmpTwin, ISnmpListener)>(() => Bind(key))).Value;
                await twin.WriteAsync(sample, stop).ConfigureAwait(false);
                if (_waiting.TryGetValue(name, out TaskCompletionSource<SnmpTwin>? waiting)) waiting.TrySetResult(twin);
            }
        }
        catch (OperationCanceledException)
        {
            // disposed
        }
    }

    private (SnmpTwin Twin, ISnmpListener Listener) Bind(string name)
    {
        IPEndPoint endPoint = _bind(name);
        var twin = new SnmpTwin(new SnmpTarget { Name = name, EndPoint = endPoint }, _mib);
        return (twin, twin.Serve(endPoint, _community, codec: _codec, logger: _logger));
    }

    /// <summary>Stop feeding and close every socket.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        await _stop.CancelAsync().ConfigureAwait(false);
        foreach (TaskCompletionSource<SnmpTwin> waiting in _waiting.Values) waiting.TrySetException(new ObjectDisposedException(nameof(SnmpServedTwins)));
        try { await _feeding.ConfigureAwait(false); } catch (OperationCanceledException) { /* stopping */ }
        foreach (Lazy<(SnmpTwin Twin, ISnmpListener Listener)> lazy in _served.Values)
            if (lazy.IsValueCreated) await lazy.Value.Listener.DisposeAsync().ConfigureAwait(false);
        _stop.Dispose();
    }
}
