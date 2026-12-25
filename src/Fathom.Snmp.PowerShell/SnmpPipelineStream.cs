// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Management.Automation;

namespace Fathom.PowerShell;

/// <summary>
/// <b>A stream the SDK yields, written to the pipeline as it arrives.</b> The data plane (<c>Watch-SnmpValue</c>)
/// and a receiver (<c>Receive-SnmpTrap</c>) are both an <see cref="IAsyncEnumerable{T}"/> with no end to measure
/// against; a cmdlet writes from the pipeline thread only, so the stream is read there, one awaited move at a time.
/// </summary>
/// <remarks>
/// While the next item is awaited, what the config logs goes out as it arrives (a rule at Warning is a warning
/// record, a refused notification an error) — the wait is on both, and one wait on the log is kept across items,
/// never one per item. The bar is a count, since a stream has no length: how many, and the last.
/// </remarks>
internal static class SnmpPipelineStream
{
    /// <summary>
    /// Writes what <paramref name="reading"/> yields, each object whole, until the stream ends, <paramref name="stopping"/>
    /// fires or <paramref name="first"/> have gone; disposes the cursor and answers how many went.
    /// </summary>
    /// <param name="cmdlet">The cmdlet writing.</param>
    /// <param name="fathom">The config whose log is relayed meanwhile.</param>
    /// <param name="reading">The cursor; this disposes it.</param>
    /// <param name="first">Stop after this many; never when <see langword="null"/>.</param>
    /// <param name="activity">The progress bar's activity.</param>
    /// <param name="noun">What is counted, plural (<c>sample(s)</c>).</param>
    /// <param name="last">The last item, as the bar names it.</param>
    /// <param name="stopping">The pipeline's stop, and any limit of the cmdlet's own.</param>
    /// <param name="settled">When <paramref name="first"/> ends it: returns once all the log says of the last item is logged.</param>
    /// <param name="view">The item as the shell is given it; the item itself when omitted.</param>
    public static int Write<T>(PSCmdlet cmdlet, FathomHost fathom, IAsyncEnumerator<T> reading, int? first,
        string activity, string noun, Func<T, string> last, CancellationToken stopping, Func<T, CancellationToken, Task>? settled = null, Func<T, object>? view = null)
    {
        PowerShellLoggerProvider? log = PowerShellLog.Of(fathom);
        Task<bool>? logged = null;
        int written = 0;
        T? shown = default;
        long since = TimeProvider.System.GetTimestamp();
        try
        {
            while (first is not { } limit || written < limit)
            {
                Task<bool> next = reading.MoveNextAsync().AsTask();
                while (log is not null)
                {
                    logged ??= log.Records.WaitToReadAsync(stopping).AsTask();
                    if (Task.WhenAny(next, logged).GetAwaiter().GetResult() == next) break;
                    if (!logged.IsCompletedSuccessfully || !logged.Result) log = null;    // stopped, or the config ended: nothing more to wait for
                    logged = null;
                    cmdlet.WriteLog(fathom);
                }

                if (!next.GetAwaiter().GetResult()) break;
                cmdlet.WriteLog(fathom);
                T current = reading.Current;
                shown = current;
                // Whole: a notification is also the list of its varbinds, and is one object on the pipeline.
                cmdlet.WriteObject(view is null ? current : view(current), enumerateCollection: false);
                ++written;
                if (TimeProvider.System.GetElapsedTime(since) > TimeSpan.FromMilliseconds(250) || written == 1)
                {
                    since = TimeProvider.System.GetTimestamp();
                    cmdlet.WriteProgress(new ProgressRecord(1, activity, $"{written:N0} {noun}, last {last(current)}")
                    {
                        PercentComplete = first is { } of ? (int)Math.Min(100, written * 100L / of) : -1,
                    });
                }
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested) { /* stopped, or the cmdlet's own limit */ }
        finally
        {
            if (written > 0) cmdlet.WriteProgress(new ProgressRecord(1, activity, $"{written:N0} {noun}") { RecordType = ProgressRecordType.Completed });
            reading.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        if (written > 0 && written == first && settled is not null) Settle(settled, shown!, stopping);
        cmdlet.WriteLog(fathom);
        return written;
    }

    // What the rules say of the last item is logged beside this stream, not in it, so when -First ends the command the
    // record may be a moment away: written by the next command, it was read as that command's (beta PSB-013).
    private static void Settle<T>(Func<T, CancellationToken, Task> settled, T last, CancellationToken stopping)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        limit.CancelAfter(TimeSpan.FromSeconds(2));
        try { settled(last, limit.Token).GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { /* the rules never saw it, or the pipeline stopped */ }
    }
}
