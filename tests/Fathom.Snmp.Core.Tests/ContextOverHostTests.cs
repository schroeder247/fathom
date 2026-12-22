// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A host an application built has a context too, borrowed.</b> <c>FathomContext.From</c> builds a host and owns it; a
/// server already has one. Composed with <c>builder.AddFathom()</c>, the host's own <c>Fathom</c> configuration gains
/// the context's writable layer, and <see cref="FathomContext.Over"/> is the context over the host -- so a write through
/// it, the API's <c>PUT /configuration</c> and an attached shell's are one write to one provider, and the host's tree
/// follows (design/SERVER-DESIGN.md §13, phase 0a). Borrowed: it never stops or disposes the host it was given.
/// </summary>
public sealed class ContextOverHostTests
{
    private static HostApplicationBuilder Builder()
    {
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Fathom:Environments:lab:Scopes:dc-a:Targets:core-1:Address"] = "10.0.0.1",
            ["Fathom:Environments:lab:Scopes:dc-a:Targets:core-2:Address"] = "10.0.0.2",
        });
        return builder;
    }

    private static string[] Targets(IHost host) => [.. host.Services.GetRequiredService<FathomEnvironments>().Targets.Select(node => node.Target.Name)];

    [Fact]
    public void A_write_through_a_hosts_context_is_what_the_host_then_runs()
    {
        HostApplicationBuilder builder = Builder();
        builder.AddFathom();
        using IHost host = builder.Build();

        FathomContext.Over(host).Set("Environments:lab:Scopes:dc-a:Targets:core-3", new Dictionary<string, object?> { ["Address"] = "10.0.0.3" });

        Assert.Equal(["core-1", "core-2", "core-3"], Targets(host));
    }

    /// <summary>
    /// The host's own configuration layers key by key, and a list's keys are its indices: written there, one target over
    /// two would leave the second. The context's layer owns a list it writes, so the host's list is replaced whole.
    /// </summary>
    /// <summary>
    /// The layer is over the host's configuration as it stands when the host is built, not as it stood at the call: a
    /// source the builder gains after <c>builder.AddFathom()</c> -- a file added later in <c>Program.cs</c> -- is in it.
    /// </summary>
    [Fact]
    public void A_source_the_builder_gains_after_AddFathom_is_in_the_hosts_configuration()
    {
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.AddFathom();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Fathom:Environments:lab:Scopes:dc-a:Targets:core-1:Address"] = "10.0.0.1",
        });
        using IHost host = builder.Build();

        Assert.Equal(["core-1"], Targets(host));
    }

    [Fact]
    public void A_list_written_over_the_hosts_own_replaces_it_whole()
    {
        HostApplicationBuilder builder = Builder();
        builder.AddFathom();
        using IHost host = builder.Build();

        FathomContext.Over(host).Set("Environments:lab:Scopes:dc-a:Targets", new object?[] { new Dictionary<string, object?> { ["Name"] = "edge-1", ["Address"] = "10.0.0.9" } });

        Assert.Equal(["edge-1"], Targets(host));
    }

    /// <summary>
    /// What is in force over a host names the host's own sources beneath the layer, and the layer's keys as set in place.
    /// (A write into a list takes the whole list into the layer, so the key written here is one outside the targets.)
    /// </summary>
    [Fact]
    public void A_hosts_context_says_who_said_each_key()
    {
        HostApplicationBuilder builder = Builder();
        builder.AddFathom();
        using IHost host = builder.Build();
        FathomContext context = FathomContext.Over(host);

        context.Set("Environments:lab:Interval", "00:00:30");

        Dictionary<string, string> sources = context.GetEffectiveConfiguration().ToDictionary(value => value.Key, value => value.Source, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("memory", sources["Environments:lab:Scopes:dc-a:Targets:core-1:Address"]);
        Assert.Equal("set in place", sources["Environments:lab:Interval"]);
    }

    [Fact]
    public async Task A_borrowed_context_never_stops_or_disposes_the_host_it_was_given()
    {
        HostApplicationBuilder builder = Builder();
        builder.AddFathom();
        using IHost host = builder.Build();
        await host.StartAsync(TestContext.Current.CancellationToken);
        FathomContext context = FathomContext.Over(host);

        await context.StopAsync(TestContext.Current.CancellationToken);
        await context.DisposeAsync();

        Assert.False(host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping.IsCancellationRequested);
        Assert.Equal(["core-1", "core-2"], Targets(host));                                       // its services were not disposed
        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public void A_host_composed_without_the_writable_layer_is_told_how_to_have_one()
    {
        HostApplicationBuilder builder = Builder();
        builder.Services.AddFathom();
        using IHost host = builder.Build();

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => FathomContext.Over(host));
        Assert.Contains("builder.AddFathom()", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The accessor the API writes through holds the host's context as it is made, so no start order -- the server's
    /// hosted service starting before Fathom's -- can leave a request with no context to write through.
    /// </summary>
    [Fact]
    public void The_accessor_the_api_writes_through_is_the_hosts_context_whatever_has_started()
    {
        HostApplicationBuilder builder = Builder();
        builder.AddFathom();
        using IHost host = builder.Build();                                                    // not started

        Assert.Same(host.Services.GetRequiredService<FathomContext>(), host.Services.GetRequiredService<FathomContextAccessor>().Context);
    }

    /// <summary>
    /// The host's configuration is followed from the host's start, before anything asked for the context: a change that
    /// would not compose is refused, the last good configuration stays live, and the refusal is said (event 1027).
    /// </summary>
    [Fact]
    public async Task A_change_to_the_hosts_configuration_that_would_not_compose_is_refused_and_said_from_its_start()
    {
        static Dictionary<string, object?> Lab(string interval) => new(StringComparer.OrdinalIgnoreCase)
        {
            ["Environments"] = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["lab"] = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Interval"] = interval,
                    ["Targets"] = new Dictionary<string, object?> { ["core-1"] = new Dictionary<string, object?> { ["Address"] = "10.0.0.1" } },
                },
            },
        };
        var file = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { ["Fathom"] = Lab("00:00:05") };
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Configuration.Sources.Add(new FathomConfigurationSource(file));
        builder.Logging.AddFakeLogging();
        builder.AddFathom();
        using IHost host = builder.Build();
        await host.StartAsync(TestContext.Current.CancellationToken);

        file["Fathom"] = Lab("banana");
        ((IConfigurationRoot)host.Services.GetRequiredService<IConfiguration>()).Reload();          // the path a saved file takes

        Assert.Equal(TimeSpan.FromSeconds(5), host.Services.GetRequiredService<IOptionsMonitor<FathomConfiguration>>().CurrentValue.Environments["lab"].Interval);
        FakeLogRecord said = Assert.Single(host.Services.GetRequiredService<FakeLogCollector>().GetSnapshot(), record => record.Id.Id == 1027);
        Assert.Equal(LogLevel.Warning, said.Level);
        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// A host composed with <c>builder.Services.AddFathom()</c> -- the worker template's door -- says a refused change too
    /// (beta DEV-003): once, however often the change's token fires, and again when the configuration validates (1028).
    /// </summary>
    [Fact]
    public async Task A_change_a_services_composed_host_refuses_is_said_once()
    {
        static Dictionary<string, object?> Lab(string interval) => new(StringComparer.OrdinalIgnoreCase)
        {
            ["Environments"] = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["lab"] = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Interval"] = interval,
                    ["Targets"] = new Dictionary<string, object?> { ["core-1"] = new Dictionary<string, object?> { ["Address"] = "10.0.0.1" } },
                },
            },
        };
        var file = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { ["Fathom"] = Lab("00:00:05") };
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Configuration.Sources.Add(new FathomConfigurationSource(file));
        builder.Logging.AddFakeLogging();
        builder.Services.AddFathom();
        using IHost host = builder.Build();
        await host.StartAsync(TestContext.Current.CancellationToken);
        _ = host.Services.GetRequiredService<FathomEnvironments>();
        var root = (IConfigurationRoot)host.Services.GetRequiredService<IConfiguration>();
        FakeLogCollector log = host.Services.GetRequiredService<FakeLogCollector>();

        file["Fathom"] = Lab("banana");
        // The options' own monitor throws out of the token's callbacks here; a file watcher's thread swallows it.
        _ = Record.Exception(root.Reload);
        _ = Record.Exception(root.Reload);                                                         // a saved file's token fires twice

        FakeLogRecord said = Assert.Single(log.GetSnapshot(), record => record.Id.Id == 1027);
        Assert.Equal(LogLevel.Warning, said.Level);
        Assert.Contains("banana", said.Message, StringComparison.Ordinal);

        file["Fathom"] = Lab("00:00:07");
        root.Reload();

        Assert.Single(log.GetSnapshot(), record => record.Id.Id == 1028);
        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// A changed configuration is made once: binding is what a large configuration's reload costs, so hearing whether
    /// the options took it must not make it again.
    /// </summary>
    [Fact]
    public async Task A_change_is_bound_once()
    {
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Fathom:Environments:lab:Targets:core-1:Address"] = "10.0.0.1" });
        builder.Services.AddFathom();
        int made = 0;
        builder.Services.PostConfigure<FathomConfiguration>(_ => Interlocked.Increment(ref made));
        using IHost host = builder.Build();
        await host.StartAsync(TestContext.Current.CancellationToken);
        _ = host.Services.GetRequiredService<FathomEnvironments>();                                 // the tree follows the configuration from here
        int before = made;

        ((IConfigurationRoot)builder.Configuration).Reload();

        Assert.Equal(1, made - before);
        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// What a write says is what the next line reads, though a followed file is being taken on another thread at that
    /// moment: the framework registers for the next change only when the last one has been heard out, so a write announced
    /// in between reached nobody until then.
    /// </summary>
    [Fact]
    public async Task A_write_during_a_reload_is_read_back_at_once()
    {
        IConfigurationRoot file = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Environments:lab:Targets:core-1:Address"] = "10.0.0.1",
        }).Build();
        using var binding = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        bool hold = false;
        using FathomContext context = FathomContext.From(file, services => services.PostConfigure<FathomConfiguration>(_ =>
        {
            if (!Volatile.Read(ref hold)) return;
            Volatile.Write(ref hold, false);
            binding.Set();
            release.Wait(TimeSpan.FromSeconds(20));
        }));
        _ = context.Options;

        file["Environments:lab:Targets:core-1:Address"] = "10.0.0.2";
        Volatile.Write(ref hold, true);
        Task reload = Task.Run(file.Reload, TestContext.Current.CancellationToken);
        Assert.True(binding.Wait(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken));
        Task write = Task.Run(() => context.Set("Watches:uptime:Where", "Object.Name == \"sysUpTimeInstance\""), TestContext.Current.CancellationToken);
        Assert.NotSame(write, await Task.WhenAny(write, Task.Delay(500, TestContext.Current.CancellationToken)));      // it waits its turn
        release.Set();

        await write;
        Assert.True(context.Options.Watches.ContainsKey("uptime"));
        await reload;
        Assert.Equal("10.0.0.2", context["Environments:lab:Targets:core-1:Address"]);
    }
}
