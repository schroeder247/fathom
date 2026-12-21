// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
namespace Fathom;

/// <summary>
/// Holds a receiver's one-reader claim, and gives it back on dispose (<c>release</c>): every
/// notification receiver serves one stream out, and this is how each enumerator says so.
/// </summary>
/// <remarks>
/// The release cannot live in the iterator's <c>finally</c>: an async iterator's body does not run until
/// the first <c>MoveNextAsync</c>, so taking an enumerator and dropping it without iterating would leave
/// the claim held and the receiver unreadable for the rest of its life. Claim and release have to be
/// symmetric, and disposal is the only thing that always happens.
/// <para>
/// Closing is always safe, even with a move in flight -- a reader that wrapped <c>MoveNextAsync</c> in a
/// timeout and gave up. The compiler's iterator refuses to dispose mid-move (<see cref="NotSupportedException"/>),
/// so the pending move is cancelled and awaited first, and only then is the iterator disposed.
/// </para>
/// </remarks>
internal sealed class SnmpSingleReader<T>(Action release, IAsyncEnumerator<T> inner, CancellationTokenSource closing)
    : IAsyncEnumerator<T>
{
    private int _released;
    private Task<bool>? _moving;

    public T Current => inner.Current;

    public ValueTask<bool> MoveNextAsync()
    {
        ValueTask<bool> move = inner.MoveNextAsync();
        if (move.IsCompleted) return move;
        Task<bool> moving = move.AsTask();
        _moving = moving;
        return new ValueTask<bool>(moving);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _released, 1) != 0) return;
        await closing.CancelAsync().ConfigureAwait(false);
        if (_moving is { IsCompleted: false } moving)
        {
            try { await moving.ConfigureAwait(false); }
            catch (OperationCanceledException) { /* the move we just cancelled */ }
        }

        try { await inner.DisposeAsync().ConfigureAwait(false); }
        finally
        {
            closing.Dispose();
            release();
        }
    }
}
