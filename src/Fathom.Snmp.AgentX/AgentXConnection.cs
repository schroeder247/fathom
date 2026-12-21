// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Buffers;
using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Runtime.CompilerServices;

namespace Fathom;

/// <summary>
/// <b>One AgentX transport connection</b> (RFC 2741 §8), for either role: the PDUs that arrive on it, as a stream,
/// and the PDUs sent on it, one whole PDU at a time.
/// </summary>
/// <remarks>
/// <para>
/// A stream transport delivers bytes, not PDUs (§8.1: a receiver must handle a PDU split across reads), so the read
/// side is a <see cref="PipeReader"/>: it holds what has arrived until a whole header and payload have, and the
/// framing is the header's own length. A Response is not part of the stream: it completes the request that is
/// waiting for it, matched by packetID and checked against its session and transaction (§7.2.5.1 step 2).
/// </para>
/// <para>
/// §8.1 forbids interleaving PDUs, so writes take a gate, and a write that has begun is finished on the connection's
/// own lifetime rather than abandoned on a caller's cancellation, which would leave half a PDU on the stream.
/// </para>
/// </remarks>
internal sealed class AgentXConnection : IAsyncDisposable
{
    private readonly Stream _stream;
    private readonly PipeReader _reader;
    private readonly SemaphoreSlim _writing = new(1, 1);
    // The pipe's one reader at a time: a read and its advance hold it, and disposal takes it before completing the
    // reader, since a StreamPipeReader completed under a pending read returns that read's pooled segments under it.
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "a SemaphoreSlim holds no handle unless AvailableWaitHandle is read, which nothing does; a read loop that comes back after disposal still takes and lets go of its turn")]
    private readonly SemaphoreSlim _reading = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly ConcurrentDictionary<uint, (AgentXHeader Request, TaskCompletionSource<AgentXResponse> Answer)> _waiting = new();
    private int _packets;
    private int _disposed;
    private uint? _opening;

    public AgentXConnection(Stream stream, string remote)
    {
        _stream = stream;
        _reader = PipeReader.Create(stream, new StreamPipeReaderOptions(leaveOpen: true));
        Remote = remote;
    }

    /// <summary>The peer, as the endpoint grammar spells it.</summary>
    public string Remote { get; }

    /// <summary>A packetID for a PDU this side sends (§6.1): one counter per connection, so a Response finds its request.</summary>
    public uint NextPacketId() => unchecked((uint)Interlocked.Increment(ref _packets));

    /// <summary>
    /// The PDUs that arrive, Responses aside, until the peer closes the connection. A header that cannot be trusted
    /// (§7.1 step 6) ends the stream with an <see cref="InvalidDataException"/>: nothing after it can be framed.
    /// </summary>
    public async IAsyncEnumerable<AgentXPdu> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using CancellationTokenSource reading = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        var arrived = new List<AgentXPdu>();
        try
        {
            while (await ReadOnceAsync(arrived, reading.Token).ConfigureAwait(false) is { } more)
            {
                foreach (AgentXPdu pdu in arrived)
                {
                    if (pdu is AgentXResponse response) Route(response);
                    else yield return pdu;
                }
                arrived.Clear();
                if (!more) yield break;
            }
        }
        finally
        {
            Abandon();
        }
    }

    // One read, framed and advanced under the read turn, which is let go before anything is yielded: true while the
    // stream goes on, false for its last frames, null once it has ended with nothing to hand on.
    private async ValueTask<bool?> ReadOnceAsync(List<AgentXPdu> arrived, CancellationToken cancellationToken)
    {
        await _reading.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            if (await NextAsync(cancellationToken).ConfigureAwait(false) is not { } result) return null;
            ReadOnlySequence<byte> buffer = result.Buffer;
            bool advanced;
            try
            {
                while (TryFrame(ref buffer, out AgentXPdu? pdu)) arrived.Add(pdu);
            }
            finally
            {
                advanced = Advance(buffer);
            }
            return advanced ? !(result.IsCompleted || result.IsCanceled) : null;
        }
        finally
        {
            _reading.Release();
        }
    }

    // Hands the unframed rest back to the pipe. False once disposal has completed the reader under a read that had
    // already returned: the advance is the read's second half, and it ends the stream as NextAsync ends it.
    private bool Advance(ReadOnlySequence<byte> rest)
    {
        try
        {
            _reader.AdvanceTo(rest.Start, rest.End);
            return true;
        }
        catch (InvalidOperationException) when (_lifetime.IsCancellationRequested)
        {
            return false;
        }
    }

    // The next read, or nothing once the connection is disposed under it: disposal ends the stream, it is not a failure.
    // A caller's own cancellation still surfaces as one.
    private async ValueTask<ReadResult?> NextAsync(CancellationToken cancellationToken)
    {
        if (_lifetime.IsCancellationRequested) return null;
        try
        {
            return await _reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ended) when (_lifetime.IsCancellationRequested && ended is OperationCanceledException or InvalidOperationException or ObjectDisposedException)
        {
            return null;
        }
    }

    private static bool TryFrame(ref ReadOnlySequence<byte> buffer, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out AgentXPdu? pdu)
    {
        pdu = null;
        if (buffer.Length < AgentXHeader.Size) return false;

        Span<byte> head = stackalloc byte[AgentXHeader.Size];
        buffer.Slice(0, AgentXHeader.Size).CopyTo(head);
        if (!AgentXCodec.TryReadHeader(head, out AgentXHeader header, out int length, out string? fatal))
            throw new InvalidDataException(fatal);
        if (buffer.Length < AgentXHeader.Size + length) return false;

        ReadOnlySequence<byte> payload = buffer.Slice(AgentXHeader.Size, length);
        pdu = payload.IsSingleSegment
            ? AgentXCodec.Decode(header, payload.FirstSpan)
            : AgentXCodec.Decode(header, payload.ToArray());
        buffer = buffer.Slice(AgentXHeader.Size + length);
        return true;
    }

    private void Answer(AgentXResponse response)
    {
        // An answer to nothing this side asked -- late, after its request timed out, or for another session -- is
        // dropped (§7.2.5.1 step 2), as an unmatched SNMP response is.
        if (_waiting.TryGetValue(response.Header.PacketId, out var waiting)
            && waiting.Request.SessionId == response.Header.SessionId
            && waiting.Request.TransactionId == response.Header.TransactionId
            && _waiting.TryRemove(response.Header.PacketId, out _))
            waiting.Answer.TrySetResult(response);
    }

    /// <summary>
    /// The Response an Open gets carries the session the master assigned, which the Open could not know, so it is
    /// matched by packetID alone.
    /// </summary>
    private void AnswerOpen(AgentXResponse response)
    {
        if (_waiting.TryRemove(response.Header.PacketId, out var waiting)) waiting.Answer.TrySetResult(response);
    }

    /// <summary>Send one PDU, whole.</summary>
    public async ValueTask SendAsync(AgentXPdu pdu, CancellationToken cancellationToken)
    {
        byte[] encoded = AgentXCodec.Encode(pdu);
        await _writing.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _stream.WriteAsync(encoded, _lifetime.Token).ConfigureAwait(false);
            await _stream.FlushAsync(_lifetime.Token).ConfigureAwait(false);
        }
        finally
        {
            _writing.Release();
        }
    }

    /// <summary>
    /// Send a PDU and wait for its Response, for at most <paramref name="timeout"/> on <paramref name="time"/>: a
    /// <see cref="TimeoutException"/> when none comes, an <see cref="IOException"/> when the connection ends first.
    /// </summary>
    public async Task<AgentXResponse> RequestAsync(AgentXPdu pdu, TimeSpan timeout, TimeProvider time, CancellationToken cancellationToken)
    {
        var answer = new TaskCompletionSource<AgentXResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        uint packet = pdu.Header.PacketId;
        _waiting[packet] = (pdu.Header, answer);
        try
        {
            if (_lifetime.IsCancellationRequested) throw Closed();
            await SendAsync(pdu, cancellationToken).ConfigureAwait(false);
            return await answer.Task.WaitAsync(timeout, time, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _waiting.TryRemove(packet, out _);
        }
    }

    /// <summary>Open a session (§7.1.1): the request whose Response names a session the request could not.</summary>
    public async Task<AgentXResponse> OpenAsync(AgentXOpen open, TimeSpan timeout, TimeProvider time, CancellationToken cancellationToken)
    {
        var answer = new TaskCompletionSource<AgentXResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        _waiting[open.Header.PacketId] = (open.Header, answer);
        _opening = open.Header.PacketId;
        try
        {
            await SendAsync(open, cancellationToken).ConfigureAwait(false);
            return await answer.Task.WaitAsync(timeout, time, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _waiting.TryRemove(open.Header.PacketId, out _);
            _opening = null;
        }
    }

    // Responses route through here: the one to an Open in flight by packetID alone, every other by all three ids.
    private void Route(AgentXResponse response)
    {
        if (_opening == response.Header.PacketId) AnswerOpen(response);
        else Answer(response);
    }

    // Everything waiting on this connection learns it has ended, now, rather than at its timeout.
    private void Abandon()
    {
        foreach (uint packet in _waiting.Keys)
            if (_waiting.TryRemove(packet, out var waiting)) waiting.Answer.TrySetException(Closed());
    }

    private IOException Closed() => new($"the AgentX connection with {Remote} has ended");

    public async ValueTask DisposeAsync()
    {
        // Once, whoever comes first: a stopping master and the connection's own reader both end it, and a second pass
        // that got in before the first cancelled would cancel a source the first has since disposed.
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        await _lifetime.CancelAsync().ConfigureAwait(false);
        Abandon();
        _reader.CancelPendingRead();
        await _reading.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        await _reader.CompleteAsync().ConfigureAwait(false);
        _reading.Release();
        await _stream.DisposeAsync().ConfigureAwait(false);
        _lifetime.Dispose();
        _writing.Dispose();
    }
}
