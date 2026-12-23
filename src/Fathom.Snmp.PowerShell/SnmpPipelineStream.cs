// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Management.Automation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Fathom.PowerShell;

/// <summary>
/// <b>A stream the SDK yields, written to the pipeline as it arrives.</b> The data plane (<c>Watch-SnmpValue</c>)
/// and a receiver (<c>Receive-SnmpTrap</c>) are both an <see cref="IAsyncEnumerable{T}"/> with no end to measure
/// against; a cmdlet writes from the pipeline thread only, so the stream is read there, one awaited move at a time.
/// </summary>
/// <remarks>
/// While the next item is awaited, what the context logs goes out as it arrives (a rule at Warning is a warning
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
    /// <param name="context">The context whose log is relayed meanwhile.</param>
    /// <param name="reading">The cursor; this disposes it.</param>
    /// <param name="first">Stop after this many; never when <see langword="null"/>.</param>
    /// <param name="activity">The progress bar's activity.</param>
    /// <param name="noun">What is counted, plural (<c>sample(s)</c>).</param>
    /// <param name="last">The last item, as the bar names it.</param>
    /// <param name="stopping">The pipeline's stop, and any limit of the cmdlet's own.</param>
    public static int Write<T>(PSCmdlet cmdlet, FathomContext context, IAsyncEnumerator<T> reading, int? first,
        string activity, string noun, Func<T, string> last, CancellationToken stopping)
    {
        PowerShellLoggerProvider? log = PowerShellLog.Of(context);
        Task<bool>? logged = null;
        int written = 0;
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
                    if (!logged.IsCompletedSuccessfully || !logged.Result) log = null;    // stopped, or the context ended: nothing more to wait for
                    logged = null;
                    cmdlet.WriteLog(context);
                }

                if (!next.GetAwaiter().GetResult()) break;
                cmdlet.WriteLog(context);
                T current = reading.Current;
                // Whole: a notification is also the list of its varbinds, and is one object on the pipeline.
                cmdlet.WriteObject(current, enumerateCollection: false);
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

        cmdlet.WriteLog(context);
        if (written == first) Settle(cmdlet, context, log);
        return written;
    }

    // What the rules say of the last items is logged beside this stream, not in it, so when -First ends the command the
    // record may be a moment away: written by the next command, it was read as that command's (beta PSB-013).
    private static void Settle(PSCmdlet cmdlet, FathomContext context, PowerShellLoggerProvider? log)
    {
        if (log is null || !context.Services.GetRequiredService<IOptionsMonitor<FathomConfiguration>>().CurrentValue.Watches.Values.Any(watch => watch.Rules.Count > 0)) return;
        using var moment = new CancellationTokenSource(TimeSpan.FromMilliseconds(100), TimeProvider.System);
        try
        {
            while (log.Records.WaitToReadAsync(moment.Token).AsTask().GetAwaiter().GetResult()) cmdlet.WriteLog(context);
        }
        catch (OperationCanceledException) { /* the moment is over */ }
    }
}
