// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

// Standalone consumer. The gates establish ordering, the deadline only limits a broken run.
using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
var ct = deadline.Token;
int failed = 0;
void Check(string what, bool ok)
{
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {what}");
    if (!ok) failed++;
}

static FathomHost Create(Gate gate) => FathomHost.From(new FathomConfig(), services => services.AddSingleton<IHostedService>(_ => gate));

foreach (bool fail in new[] { false, true })
{
    var gate = new Gate { FailStart = fail };
    gate.StopRelease.SetResult();
    await using var host = Create(gate);
    Task first = host.StartAsync(ct);
    await gate.StartEntered.Task.WaitAsync(ct);
    Task second = host.StartAsync(ct);
    bool premature = second.IsCompleted;
    gate.StartRelease.SetResult();
    async Task<bool> ReportsFailure(Task task)
    {
        try { await task.WaitAsync(ct); return false; }
        catch (InvalidOperationException error) when (error.Message == "startup failed") { return true; }
    }
    Check("first start reports actual outcome", await ReportsFailure(first) == fail);
    Check("overlapping start waits for readiness (fail=" + fail + ")", !premature);
    Check("overlapping start reports actual outcome (fail=" + fail + ")", await ReportsFailure(second) == fail);
    Check("single startup invocation", gate.Starts == 1);
}

{
    var gate = new Gate();
    gate.StartRelease.SetResult();
    await using var host = Create(gate);
    await host.StartAsync(ct);
    Task first = host.StopAsync(ct);
    await gate.StopEntered.Task.WaitAsync(ct);
    Task second = host.StopAsync(ct);
    bool premature = second.IsCompleted;
    gate.StopRelease.SetResult();
    await Task.WhenAll(first, second).WaitAsync(ct);
    Check("overlapping stop waits for shutdown", !premature);
    Check("single shutdown invocation", gate.Stops == 1);
}

{
    var gate = new Gate { FailStop = true };
    gate.StartRelease.SetResult();
    gate.StopRelease.SetResult();
    var host = Create(gate);
    await host.StartAsync(ct);
    bool reported = false;
    try { await host.DisposeAsync(); }
    catch (InvalidOperationException error) when (error.Message == "shutdown failed") { reported = true; }
    Check("shutdown exception is reported", reported);
    Check("provider disposes its owned singleton even when shutdown fails", gate.Disposed);
    if (!gate.Disposed) await host.DisposeAsync();
    Check("control: singleton is disposable by provider", gate.Disposed);
}

{
    var gate = new Gate();
    gate.StartRelease.SetResult();
    gate.StopRelease.SetResult();
    await using (var host = Create(gate))
    {
        await host.StartAsync(ct);
        await host.StartAsync(ct);
    }
    Check("normal disposal after repeated start", gate.Starts == 1 && gate.Stops == 1 && gate.Disposed);
}
Console.WriteLine($"FAILED CHECKS {failed}");
return failed == 0 ? 0 : 1;

sealed class Gate : IHostedService, IAsyncDisposable
{
    public TaskCompletionSource StartEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource StartRelease { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource StopEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource StopRelease { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public bool FailStart { get; init; }
    public bool FailStop { get; init; }
    public bool Disposed { get; private set; }
    public int Starts, Stops;

    public async Task StartAsync(CancellationToken token)
    {
        Interlocked.Increment(ref Starts);
        StartEntered.TrySetResult();
        await StartRelease.Task.WaitAsync(token);
        if (FailStart) throw new InvalidOperationException("startup failed");
    }

    public async Task StopAsync(CancellationToken token)
    {
        Interlocked.Increment(ref Stops);
        StopEntered.TrySetResult();
        await StopRelease.Task.WaitAsync(token);
        if (FailStop) throw new InvalidOperationException("shutdown failed");
    }

    public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
}
