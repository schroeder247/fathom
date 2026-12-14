// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>An agent a test controls, and reads back.</b> It answers as the agent it wraps, records every request it is
/// asked, and, when the test says, stays silent, declines the next requests, or answers late on its clock.
/// </summary>
/// <remarks>
/// <para>
/// Fake in the sense the framework's own testing packages give the word (<c>FakeTimeProvider</c>, <c>FakeLogger</c>):
/// a working implementation a test drives and inspects, not a stand-in. Serve it as any agent is served,
/// <c>fake.Serve()</c> on loopback, and the codec, the exchange, the retransmit and the timeout the code under test
/// meets are the ones production meets.
/// </para>
/// <para>
/// A declined request is answered with nothing, as a dark target or a wrong community is on the wire: SNMP has no
/// "no" for either, so the manager sees a timeout. <see cref="Decline(int)"/> is the flaky target, whose first attempts
/// go unanswered and whose retransmit, the same request again, is answered.
/// </para>
/// </remarks>
public sealed class FakeSnmpAgent : ISnmpAgent
{
    private readonly ISnmpAgent _agent;
    private readonly TimeProvider _clock;
    private readonly Lock _gate = new();
    private readonly List<SnmpMessage> _requests = [];
    private bool _silent;
    private int _declines;
    private TimeSpan _latency;

    /// <summary>A fake agent that answers as <paramref name="agent"/> does, waiting out any latency on the system clock.</summary>
    /// <param name="agent">What answers the requests it does not decline.</param>
    public FakeSnmpAgent(ISnmpAgent agent)
        : this(agent, TimeProvider.System)
    {
    }

    /// <summary>A fake agent that answers as <paramref name="agent"/> does, waiting out any latency on <paramref name="clock"/>.</summary>
    /// <param name="agent">What answers the requests it does not decline.</param>
    /// <param name="clock">The clock its latency runs on: a <c>FakeTimeProvider</c> makes a late answer arrive when the test advances it.</param>
    public FakeSnmpAgent(ISnmpAgent agent, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(clock);
        _agent = agent;
        _clock = clock;
    }

    /// <summary>A fake agent that answers from <paramref name="values"/>, to any community, and writes for none.</summary>
    /// <param name="values">What it serves: a set written by hand, or a recording (<see cref="SnmpRecording.LoadSnmprec(string, SnmpMib?)"/>).</param>
    public FakeSnmpAgent(SnmpVariableSet values)
        : this(new SnmpAgent(values ?? throw new ArgumentNullException(nameof(values))))
    {
    }

    /// <summary>Every request it was asked, answered or declined, in the order they arrived; a snapshot, taken when read.</summary>
    public IReadOnlyList<SnmpMessage> Requests
    {
        get
        {
            lock (_gate) return [.. _requests];
        }
    }

    /// <summary>Whether it declines every request: a target that has gone dark, until the test sets it back.</summary>
    public bool Silent
    {
        get
        {
            lock (_gate) return _silent;
        }
        set
        {
            lock (_gate) _silent = value;
        }
    }

    /// <summary>How long it waits, on its clock, before it answers a request it does not decline; none by default.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public TimeSpan Latency
    {
        get
        {
            lock (_gate) return _latency;
        }
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, TimeSpan.Zero);
            lock (_gate) _latency = value;
        }
    }

    /// <summary>Decline the next <paramref name="count"/> requests, then answer again; replaces any count given before.</summary>
    /// <param name="count">How many requests go unanswered; zero answers the next one.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is negative.</exception>
    public void Decline(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        lock (_gate) _declines = count;
    }

    /// <inheritdoc/>
    public async ValueTask<SnmpMessage?> HandleAsync(SnmpMessage request, SnmpRequestContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        bool declined;
        TimeSpan latency;
        lock (_gate)
        {
            _requests.Add(request);
            declined = _declines > 0 || _silent;
            if (_declines > 0) _declines--;
            latency = _latency;
        }

        if (declined) return null;
        if (latency > TimeSpan.Zero) await Task.Delay(latency, _clock, cancellationToken).ConfigureAwait(false);
        return await _agent.HandleAsync(request, context, cancellationToken).ConfigureAwait(false);
    }
}
