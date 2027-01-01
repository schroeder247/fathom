// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Fathom.Core.Tests;

public sealed class FathomHostLifecycleTests
{
    private static FathomHost Own(Service service)
        => FathomHost.From(new FathomConfig(), services => services.AddSingleton<IHostedService>(_ => service));

    private static Task Entered(TaskCompletionSource signal)
        => signal.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

    [Fact]
    public async Task Joining_a_start_waits_for_readiness_and_can_cancel_just_the_wait()
    {
        var service = new Service();
        await using FathomHost host = Own(service);
        Task first = host.StartAsync();
        await Entered(service.Starting);
        Task second = host.StartAsync();
        using var cancellation = new CancellationTokenSource();
        Task leaving = host.StartAsync(cancellation.Token);
        cancellation.Cancel();
        bool ready = second.IsCompleted;
        service.Ready.SetResult();
        await Task.WhenAll(first, second);

        Assert.False(ready);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => leaving);
        Assert.Equal(1, service.Starts);
    }

    [Fact]
    public async Task A_start_during_failed_start_cleanup_gets_the_original_error()
    {
        var service = new Service { HoldStop = true };
        await using FathomHost host = Own(service);
        Task first = host.StartAsync();
        await Entered(service.Starting);
        var failure = new InvalidOperationException("startup failed");
        service.Ready.SetException(failure);
        await Entered(service.Stopping);
        Task second = host.StartAsync();
        bool ready = second.IsCompleted;
        service.Stopped.SetResult();

        Assert.False(ready);
        Assert.Same(failure, await Record.ExceptionAsync(() => first));
        Assert.Same(failure, await Record.ExceptionAsync(() => second));
        Assert.Equal(1, service.Starts);
    }

    [Fact]
    public async Task A_stop_requested_during_startup_waits_for_the_service_to_start()
    {
        var service = new Service();
        await using FathomHost host = Own(service);
        Task first = host.StartAsync();
        await Entered(service.Starting);
        Task stop = host.StopAsync();
        bool stopped = service.Stopping.Task.IsCompleted;
        service.Ready.SetResult();
        await Task.WhenAll(first, stop);

        Assert.False(stopped);
        Assert.Equal(1, service.Stops);
    }

    [Fact]
    public async Task Overlapping_stops_and_disposals_wait_for_the_same_shutdown()
    {
        var service = new Service { HoldStop = true };
        service.Ready.SetResult();
        FathomHost host = Own(service);
        await host.StartAsync();
        Task first = host.StopAsync();
        await Entered(service.Stopping);
        Task second = host.StopAsync();
        Task dispose = host.DisposeAsync().AsTask();
        Task again = host.DisposeAsync().AsTask();
        bool premature = second.IsCompleted || dispose.IsCompleted || again.IsCompleted || service.Disposals != 0;
        service.Stopped.SetResult();
        await Task.WhenAll(first, second, dispose, again);

        Assert.False(premature);
        Assert.Equal(1, service.Stops);
        Assert.Equal(1, service.Disposals);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => host.StartAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Disposal_releases_owned_services_and_reports_a_failed_stop(bool alreadyStopping)
    {
        var service = new Service { HoldStop = true };
        service.Ready.SetResult();
        FathomHost host = Own(service);
        await host.StartAsync();
        Task? stop = alreadyStopping ? host.StopAsync() : null;
        if (alreadyStopping) await Entered(service.Stopping);
        Task dispose = host.DisposeAsync().AsTask();
        await Entered(service.Stopping);
        var failure = new InvalidOperationException("shutdown failed");
        service.Stopped.SetException(failure);

        if (stop is not null) Assert.Same(failure, await Record.ExceptionAsync(() => stop));
        Assert.Same(failure, await Record.ExceptionAsync(() => dispose));
        Assert.Equal(1, service.Disposals);
    }

    [Fact]
    public async Task Both_failures_are_available_when_shutdown_and_disposal_fail()
    {
        var release = new InvalidOperationException("release failed");
        var stop = new InvalidOperationException("stop failed");
        var service = new Service { HoldStop = true, DisposeFailure = release };
        service.Ready.SetResult();
        service.Stopped.SetException(stop);
        FathomHost host = Own(service);
        await host.StartAsync();

        AggregateException error = await Assert.ThrowsAsync<AggregateException>(() => host.DisposeAsync().AsTask());

        Assert.Collection(error.InnerExceptions, first => Assert.Same(stop, first), second => Assert.Same(release, second));
    }

    private sealed class Service : IHostedService, IAsyncDisposable
    {
        public TaskCompletionSource Starting { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Stopping { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Stopped { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool HoldStop { get; init; }
        public Exception? DisposeFailure { get; init; }
        public int Starts;
        public int Stops;
        public int Disposals;

        public Task StartAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Starts);
            Starting.TrySetResult();
            return Ready.Task.WaitAsync(cancellationToken);
        }

        public Task StopAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Stops);
            Stopping.TrySetResult();
            return HoldStop ? Stopped.Task.WaitAsync(cancellationToken) : Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            Interlocked.Increment(ref Disposals);
            return DisposeFailure is { } error ? ValueTask.FromException(error) : ValueTask.CompletedTask;
        }
    }
}
