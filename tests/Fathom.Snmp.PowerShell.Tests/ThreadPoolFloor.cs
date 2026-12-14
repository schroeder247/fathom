// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Xunit;

[assembly: AssemblyFixture(typeof(Fathom.PowerShell.Tests.ThreadPoolFloor))]

namespace Fathom.PowerShell.Tests;

/// <summary>
/// <b>These tests are a synchronous host, so the pool gets a floor that fits one.</b>
/// </summary>
/// <remarks>
/// <para>
/// In <c>pwsh</c> a cmdlet runs on the runspace's own pipeline thread, and a cmdlet that waits for the SDK's
/// async work there blocks nothing anyone else needs. Here every test calls <c>PowerShell.Invoke()</c> from an
/// xUnit worker, which is a thread-pool thread, and a cmdlet may block a second one inside. With the suite's
/// tests running in parallel, that parks every thread the pool starts with, while the SDK's own continuations
/// (the in-process agent answering, the channel completing) queue for a pool thread that the pool adds at
/// about one per second. In a full-solution run on a busy machine that stalled the suite for half an hour
/// and timed out a loopback agent at fifteen seconds; alone it passed every time.
/// </para>
/// <para>
/// Raising the minimum is the documented remedy where the blocking is inherent: "if you can't remove the
/// blocking calls", https://learn.microsoft.com/dotnet/core/diagnostics/debug-threadpool-starvation. The
/// blocking is the thing under test -- a synchronous host -- so it stays, and the floor is sized for it.
/// </para>
/// </remarks>
public sealed class ThreadPoolFloor
{
    /// <summary>Raise the pool's minimum worker threads to what a parallel synchronous host needs.</summary>
    public ThreadPoolFloor()
    {
        ThreadPool.GetMinThreads(out int workers, out int io);
        int floor = Math.Max(workers, Math.Max(32, Environment.ProcessorCount * 4));
        ThreadPool.SetMinThreads(floor, io);
    }
}
