// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.Logging.Testing;

namespace Fathom.Cli.Tests;

/// <summary>
/// <b>What an in-process agent heard, told when a read of it failed.</b> On Windows CI under a full run an agent in the
/// test host sometimes hears nothing of a CLI's requests: at d8f59bc its whole log was its listening line, with no
/// answer (1604), refusal (1605), undecodable datagram (1600) or failed receive (1613) in fifteen seconds. Two causes
/// fit -- the host's pool too starved to run the agent's loops, or the datagrams going elsewhere -- and this tells them
/// apart: it waits a little for a late answer, and says how long a trivial work item waits to run and what the pool
/// holds. A starved pool shows a long wait and a queue; datagrams that went elsewhere show a quick pool and no answer.
/// </summary>
internal static class AgentLog
{
    public static async Task<string> SaidAsync(FakeLogCollector heard)
    {
        // A starved agent answers once it is scheduled; one that never received anything stays silent.
        for (int waited = 0; waited < 50 && !heard.GetSnapshot().Any(record => record.Id.Id is 1604 or 1605); waited++)
            await Task.Delay(TimeSpan.FromMilliseconds(100), TimeProvider.System);

        long asked = TimeProvider.System.GetTimestamp();
        await Task.Run(static () => { });
        TimeSpan scheduled = TimeProvider.System.GetElapsedTime(asked);

        IEnumerable<string> lines = heard.GetSnapshot().Select(record => $"{record.Timestamp:HH:mm:ss.fff} [{record.Id.Id}] {record.Message}");
        return $"the agent logged (waited up to 5 s more for a late answer):\n  {string.Join("\n  ", lines)}\n"
            + $"the test host's pool: a trivial work item waited {scheduled.TotalMilliseconds:0} ms to run; "
            + $"{ThreadPool.ThreadCount} thread(s), {ThreadPool.PendingWorkItemCount} item(s) queued, {ThreadPool.CompletedWorkItemCount} completed";
    }
}
