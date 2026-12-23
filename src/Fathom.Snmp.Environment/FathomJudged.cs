// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Concurrent;
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>How far a plane's rules have read.</b> The rules are a reader of the plane beside every other, so what a rule says of a
/// sample may be said after another reader has shown it. A reader about to stop asks here, and what is said of its last
/// sample is said while it still listens.
/// </summary>
public sealed class FathomJudged : IDisposable
{
    private readonly FathomLogTap? _tap;
    private readonly ConcurrentDictionary<(string? Environment, string? Scope, string? Target, Oid Object), DateTimeOffset> _judged = new();
    private volatile TaskCompletionSource _moved = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Follow <paramref name="tap"/> from now on.</summary>
    /// <param name="tap">The plane's rules; <see langword="null"/> for a plane with none, which has nothing to wait for.</param>
    internal FathomJudged(FathomLogTap? tap)
    {
        _tap = tap;
        if (tap is not null) tap.Judged += Note;
    }

    /// <summary>Returns once the rules have judged <paramref name="sample"/>, and logged what they say of it.</summary>
    /// <param name="sample">A sample read from the plane since this began to follow it.</param>
    /// <param name="cancellationToken">Ends the wait: a rules reader that attached after the sample passed never judges it.</param>
    public async Task WaitAsync(SnmpVariableSample sample, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sample);
        if (_tap is null) return;
        while (true)
        {
            Task moved = _moved.Task;                                                    // taken before the look, so a judgement between the two wakes it
            if (_judged.TryGetValue(Key(sample), out DateTimeOffset at) && at >= sample.At) return;
            await moved.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_tap is not null) _tap.Judged -= Note;
    }

    private void Note(SnmpVariableSample sample)
    {
        _judged[Key(sample)] = sample.At;
        Interlocked.Exchange(ref _moved, new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();
    }

    private static (string?, string?, string?, Oid) Key(SnmpVariableSample sample) => (sample.Environment, sample.Scope, sample.Target, sample.Object.Oid);
}
