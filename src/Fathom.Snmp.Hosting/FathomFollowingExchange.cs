// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using Microsoft.Extensions.Logging;

namespace Fathom;

/// <summary>
/// <b>A socket set that follows its words.</b> <c>Exchange</c> says how a socket set is made (how many sockets, what
/// they bind, how large their buffers are), and sockets are opened once, so a set cannot be re-sized where it stands.
/// This is the set a channel holds instead: it sends on the set made from the words now in force, and a change of the
/// words opens a new set, sends on that from then on, and closes the old one once what it was waiting for has
/// answered. The <c>IOptionsMonitor</c> rule for sockets: what is held is a view, and the view is always current.
/// </summary>
/// <remarks>
/// A set that cannot be opened from the changed words (an address this host does not have) leaves the one in use in
/// use, and says so (1058): a config change never takes the wire away. Words that say nothing give the set to fall
/// back on, which is not this view's to close: an environment that stops naming an <c>Exchange</c> is back on the host's.
/// </remarks>
internal sealed class FathomFollowingExchange : ISnmpExchange
{
    // How long a replaced set is given to hear the answers it is still waiting for: longer than any timeout a
    // target is likely to say, and bounded, so a set nobody answers is still closed.
    private static readonly TimeSpan Grace = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Look = TimeSpan.FromMilliseconds(100);

    private readonly string _name;
    private readonly Func<SnmpExchangeOptions, UdpSnmpExchange> _open;
    private readonly ISnmpExchange? _otherwise;
    private readonly ILogger? _logger;
    private readonly TimeProvider _time;
    private readonly Lock _following = new();
    private SnmpExchangeOptions? _words;
    private UdpSnmpExchange? _own;
    private volatile ISnmpExchange _current;
    private bool _disposed;

    /// <param name="name">Whose set this is, as a log says it: <c>host</c>, or the environment's name.</param>
    /// <param name="words">The words in force now; <see langword="null"/> says nothing.</param>
    /// <param name="open">Opens a set from words.</param>
    /// <param name="otherwise">The set to send on while the words say nothing; a set of the defaults when <see langword="null"/>.</param>
    /// <param name="logger">Where a followed change, and one that could not be followed, is said.</param>
    /// <param name="time">The clock a replaced set's grace is counted on.</param>
    public FathomFollowingExchange(string name, SnmpExchangeOptions? words, Func<SnmpExchangeOptions, UdpSnmpExchange> open, ISnmpExchange? otherwise = null, ILogger? logger = null, TimeProvider? time = null)
    {
        _name = name;
        _open = open;
        _otherwise = otherwise;
        _logger = logger;
        _time = time ?? TimeProvider.System;
        _words = Said(words);
        _current = _words is null && otherwise is not null ? otherwise : _own = open(_words ?? new SnmpExchangeOptions());
        if (logger is not null && _own is not null) FathomLog.ExchangeOpened(logger, name, _own.Sockets, _words?.Bind ?? "any address");
    }

    // Words that say only the defaults say nothing, so a section written out empty and one left out are the same set.
    private static SnmpExchangeOptions? Said(SnmpExchangeOptions? words) => words is null || words == new SnmpExchangeOptions() ? null : words with { };

    /// <summary>Take the words now in force. The same words open nothing.</summary>
    /// <param name="words">The words; <see langword="null"/> says nothing.</param>
    public void Follow(SnmpExchangeOptions? words)
    {
        UdpSnmpExchange? replaced;
        lock (_following)
        {
            SnmpExchangeOptions? next = Said(words);
            if (_disposed || next == _words) return;

            UdpSnmpExchange? opened = null;
            if (next is not null || _otherwise is null)
            {
                try
                {
                    opened = _open(next ?? new SnmpExchangeOptions());
                }
                catch (Exception failure) when (failure is System.Net.Sockets.SocketException or ArgumentException or InvalidOperationException or FormatException)
                {
                    if (_logger is not null) FathomLog.ExchangeNotFollowed(_logger, failure, _name, failure.Message);
                    return;
                }
            }

            replaced = _own;
            _own = opened;
            _words = next;
            _current = opened ?? _otherwise!;
            if (_logger is not null) FathomLog.ExchangeFollowed(_logger, _name, opened?.Sockets ?? 0, next?.Bind ?? "any address");
        }

        if (replaced is not null) _ = RetireAsync(replaced);
    }

    // The replaced set hears out what it sent, then closes: a request in flight across a change is answered.
    private async Task RetireAsync(UdpSnmpExchange replaced)
    {
        try
        {
            long started = _time.GetTimestamp();
            while (replaced.Pending > 0 && _time.GetElapsedTime(started) < Grace)
                await Task.Delay(Look, _time).ConfigureAwait(false);
        }
        finally
        {
            await replaced.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <inheritdoc/>
    public ValueTask<ReadOnlyMemory<byte>> ExchangeAsync(ReadOnlyMemory<byte> request, int requestId, IPEndPoint target, TimeSpan timeout, CancellationToken cancellationToken = default)
        => _current.ExchangeAsync(request, requestId, target, timeout, cancellationToken);

    /// <inheritdoc/>
    public ValueTask SendAsync(ReadOnlyMemory<byte> datagram, IPEndPoint target, CancellationToken cancellationToken = default)
        => _current.SendAsync(datagram, target, cancellationToken);

    /// <summary>Close the set this view opened; a set it fell back on is its owner's.</summary>
    public async ValueTask DisposeAsync()
    {
        UdpSnmpExchange? own;
        lock (_following)
        {
            if (_disposed) return;
            _disposed = true;
            own = _own;
            _own = null;
        }

        if (own is not null) await own.DisposeAsync().ConfigureAwait(false);
    }
}
