// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Collections.Concurrent;
using System.Management.Automation;

namespace Fathom.PowerShell;

/// <summary>
/// <b>The SDK reports progress with <see cref="IProgress{T}"/>; the shell takes it on the pipeline thread.</b>
/// PowerShell's rule is that <c>WriteProgress</c> is called from the thread running the cmdlet, while the SDK's
/// work — a compile, a walk, a fan-out — runs off it. So the work runs on the thread pool, reports into a
/// <see cref="BlockingCollection{T}"/> (the BCL's producer/consumer), and the pipeline thread drains it into
/// <c>WriteProgress</c> until the work is done, then writes the record that completes the bar.
/// </summary>
internal static class SnmpProgress
{
    /// <summary>Run <paramref name="work"/> off the pipeline thread, writing what it reports as progress on it.</summary>
    /// <typeparam name="T">What the work produces.</typeparam>
    /// <param name="cmdlet">The cmdlet whose pipeline thread this is.</param>
    /// <param name="activity">The bar's activity, for the record that completes it.</param>
    /// <param name="id">The bar's id; a child bar names its parent in the records it reports.</param>
    /// <param name="work">The work, given where to report and the token the engine cancels when the pipeline stops (Ctrl+C).</param>
    public static T Run<T>(Cmdlet cmdlet, string activity, int id, Func<IProgress<ProgressRecord>, CancellationToken, T> work)
    {
        CancellationToken stopping = cmdlet.PipelineStopToken;
        using var reports = new BlockingCollection<ProgressRecord>();
        Task<T> running = Task.Run(() =>
        {
            try { return work(new Reporter(reports), stopping); }
            finally { reports.CompleteAdding(); }
        });

        try
        {
            foreach (ProgressRecord record in reports.GetConsumingEnumerable(stopping)) cmdlet.WriteProgress(record);
            return running.GetAwaiter().GetResult();
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            // The shell stopped the cmdlet. The work holds the same token, so it ends at its next await; it is
            // waited for, so that nothing still reports into the collection this method is about to dispose.
            try { running.GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { /* stopped, as asked */ }
            throw new PipelineStoppedException();
        }
        finally
        {
            // A stopped pipeline takes no more records; the shell clears the bar itself.
            if (!stopping.IsCancellationRequested)
                cmdlet.WriteProgress(new ProgressRecord(id, activity, "done") { RecordType = ProgressRecordType.Completed });
        }
    }

    private sealed class Reporter(BlockingCollection<ProgressRecord> reports) : IProgress<ProgressRecord>
    {
        public void Report(ProgressRecord value)
        {
            if (!reports.IsAddingCompleted) reports.TryAdd(value);
        }
    }
}
