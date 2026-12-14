// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using Microsoft.Extensions.Logging.Testing;

namespace Fathom.Cli.Tests;

/// <summary>
/// <b>What an in-process agent heard, told when a read of it failed.</b> On Windows CI under a full run an agent in the
/// test host sometimes hears nothing of a CLI's requests: at d8f59bc its whole log was its listening line, with no
/// answer (1604), refusal (1605), undecodable datagram (1600) or failed receive (1613) in fifteen seconds. Two causes
/// fit -- the host's pool too starved to run the agent's loops, or the datagrams going elsewhere -- and this tells them
/// apart: it waits a little for a late answer, and says how long a trivial work item waits to run and what the pool
/// holds. A starved pool shows a long wait and a queue; datagrams that went elsewhere show a quick pool and no answer.
/// On Windows it also lists every UDP socket on the agent's port: a dual-mode IPv6 socket's port is reserved only among
/// IPv6 sockets there, so another host's dual-mode socket can hold the agent's port number and take its datagrams.
/// </summary>
internal static class AgentLog
{
    public static async Task<string> SaidAsync(FakeLogCollector heard, int port)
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
            + $"{ThreadPool.ThreadCount} thread(s), {ThreadPool.PendingWorkItemCount} item(s) queued, {ThreadPool.CompletedWorkItemCount} completed"
            + (OperatingSystem.IsWindows() ? $"\nUDP sockets on port {port} (netstat -ano; this test host is PID {Environment.ProcessId}):\n  {await HoldersAsync(port)}" : "");
    }

    // Every UDP socket, either family, whose local port is this one, with its owner's PID. It has run only on Windows
    // CI, so whatever goes wrong in it is said in its place and never takes the place of the failure it reports on.
    private static async Task<string> HoldersAsync(int port)
    {
        try
        {
            return await ListHoldersAsync(port);
        }
#pragma warning disable CA1031 // a diagnostic of a failure: anything it throws is reported, not raised over the failure
        catch (Exception failed)
#pragma warning restore CA1031
        {
            return $"(netstat could not be read: {failed.GetType().Name}: {failed.Message})";
        }
    }

    private static async Task<string> ListHoldersAsync(int port)
    {
        using Process netstat = Process.Start(new ProcessStartInfo("netstat", "-ano") { RedirectStandardOutput = true, UseShellExecute = false })!;
        string all = await netstat.StandardOutput.ReadToEndAsync();
        await netstat.WaitForExitAsync();
        string[] holders = [.. all.Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.StartsWith("UDP", StringComparison.Ordinal)
                && line.Split(' ', StringSplitOptions.RemoveEmptyEntries) is [_, var local, ..] && local.EndsWith($":{port}", StringComparison.Ordinal))];
        return holders.Length == 0 ? "(none)" : string.Join("\n  ", holders);
    }
}
