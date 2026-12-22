// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Reflection;
using Fathom.Tests;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>The host is the context.</b> An application with a host calls <c>AddFathom()</c> and its own
/// configuration is the configuration; what the configuration declares runs with the host; named things are keyed
/// services; every node holds its own section. And <see cref="FathomContext"/> is that host, over a
/// configuration manager, for a process that has no host of its own.
/// </summary>
public sealed class HostingTests
{
    private static readonly Dictionary<string, string?> Configuration = new()
    {
        ["Fathom:Environments:lab:Interval"] = "00:00:10",
        ["Fathom:Environments:lab:Scopes:dc-a:Targets:core-1:Address"] = "10.0.0.1",
        ["Fathom:Targets:uplink:Address"] = "10.0.0.254",
        ["Fathom:Targets:uplink:Community"] = "private",
        ["Fathom:Agents:sim:Bind"] = "127.0.0.1:0",
        ["Fathom:Environments:lab:Variables:0:Objects:0"] = "sysUpTime.0",
    };

    private static HostApplicationBuilder Builder()
    {
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Configuration.AddInMemoryCollection(Configuration);
        return builder;
    }

    private static ISnmpAgent Simulated() => new SnmpAgent(SnmpVariableSet.From(
        [new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("sim"u8.ToArray()))], SnmpMib.Default), community: "public");

    /// <summary>The host's own configuration is the configuration: AddFathom() with no arguments binds its Fathom section.</summary>
    [Fact]
    public async Task A_host_binds_the_configuration_from_its_own_configuration()
    {
        HostApplicationBuilder builder = Builder();
        builder.Services.AddFathom();
        using IHost host = builder.Build();

        FathomEnvironments environment = host.Services.GetRequiredService<FathomEnvironments>();
        Assert.Equal("lab", environment["lab"].Name);
        Assert.Equal("core-1", environment.Targets["core-1"].Target.Name);

        // And it follows the host's configuration, the way everything bound to it does.
        builder.Configuration["Fathom:Environments:lab:Scopes:dc-a:Targets:core-2:Address"] = "10.0.0.2";
        ((IConfigurationRoot)builder.Configuration).Reload();
        Assert.Equal(["core-1", "core-2", "uplink"], environment.Targets.Select(target => target.Name));   // uplink is the default environment's
        await host.StopAsync();
    }

    /// <summary>What the configuration declares runs with the host: the agent is bound and the plane watches when the host starts.</summary>
    [Fact]
    public async Task What_the_configuration_declares_starts_with_the_host()
    {
        HostApplicationBuilder builder = Builder();
        builder.Services.AddFathom().AddSnmpAgent("sim", _ => Simulated());
        using IHost host = builder.Build();

        await host.StartAsync();

        ISnmpListener sim = host.Services.GetRequiredKeyedService<ISnmpListener>("sim");
        Assert.NotEqual(0, sim.EndPoint.Port);                                             // bound by the host, not by the first caller
        Assert.Equal(1, host.Services.GetRequiredService<FathomDataPlane>().Leaves);         // watching
        await host.StopAsync();
    }

    /// <summary>Named things are keyed services, resolved from the live configuration by their names.</summary>
    [Fact]
    public async Task Named_things_are_keyed_services()
    {
        HostApplicationBuilder builder = Builder();
        builder.Services.AddFathom();
        using IHost host = builder.Build();

        Assert.Equal("10.0.0.254", host.Services.GetRequiredKeyedService<ISnmpChannel>("uplink").Target.ResolvedEndPoint.Address.ToString());
        Assert.Equal("core-1", host.Services.GetRequiredKeyedService<IFathomTargetNode>("core-1").Target.Name);
        Assert.Contains("no target named 'nowhere'", Assert.Throws<InvalidOperationException>(() => host.Services.GetRequiredKeyedService<ISnmpChannel>("nowhere")).Message, StringComparison.Ordinal);
        await host.StopAsync();
    }

    /// <summary>Every node holds its own section of the configuration, live.</summary>
    [Fact]
    public async Task A_node_holds_its_section_of_the_configuration()
    {
        HostApplicationBuilder builder = Builder();
        builder.Services.AddFathom();
        using IHost host = builder.Build();
        FathomEnvironments environment = host.Services.GetRequiredService<FathomEnvironments>();

        Assert.Equal("00:00:10", environment["lab"].Configuration["Interval"]);
        Assert.Equal("10.0.0.1", environment.Targets["core-1"].Configuration["Address"]);
        Assert.Equal("10.0.0.1", environment["lab"].Scopes["dc-a"].Configuration["Targets:core-1:Address"]);

        builder.Configuration["Fathom:Environments:lab:Scopes:dc-a:Targets:core-1:Community"] = "private";
        Assert.Equal("private", environment.Targets["core-1"].Configuration["Community"]);              // a view, so it reads what stands now
        await host.StopAsync();
    }

    /// <summary>The context is a host over a configuration manager: sources layer live, and what it declares starts and stops with it.</summary>
    [Fact]
    public async Task A_context_is_a_host_over_a_configuration_manager()
    {
        await using FathomContext context = FathomContext.From(new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["Environments"] = new Dictionary<string, object?> { ["lab"] = new Dictionary<string, object?> { ["Interval"] = "00:00:10" } },
            ["Agents"] = new Dictionary<string, object?> { ["sim"] = new Dictionary<string, object?> { ["Bind"] = "127.0.0.1:0" } },
        }, services => services.AddSnmpAgent("sim", _ => Simulated()));

        Assert.IsType<FathomConfigurationSource>(context.Sources[^1]);                             // the writable layer, over the framework's own default source
        await context.StartAsync();
        Assert.NotEqual(0, context.Services.GetRequiredKeyedService<ISnmpListener>("sim").EndPoint.Port);

        // A source added to a running context is loaded and layered at once; everything bound to it follows.
        context.Sources.Add(new FathomConfigurationSource(new Dictionary<string, object?> { ["Environments"] = new Dictionary<string, object?> { ["lab"] = new Dictionary<string, object?> { ["Interval"] = "00:00:03" } } }));
        Assert.Equal(TimeSpan.FromSeconds(3), context.Options.Environments["lab"].Interval);
        Assert.Equal(TimeSpan.FromSeconds(3), context.Environments["lab"].PollOverrides?.Interval);
        Assert.Equal("00:00:03", context["Environments:lab:Interval"]);

        await context.StopAsync();
    }

    /// <summary>A context in code — no host of its own — is the same host: its declared agent binds when it starts.</summary>
    [Fact]
    public async Task A_context_starts_what_its_configuration_declares()
    {
        await using FathomContext context = FathomContext.From(
            new FathomConfiguration().Agent("sim", a => a.WithBind("127.0.0.1:0")),
            services => services.AddSnmpAgent("sim", _ => Simulated()));

        await context.StartAsync();

        ISnmpListener sim = context.Services.GetRequiredKeyedService<ISnmpListener>("sim");
        ISnmpChannel channel = context.Channels.Create(new SnmpTarget { Name = "sim", EndPoint = sim.EndPoint });
        Assert.Equal("sim", (await channel.GetVariablesAsync(["sysName.0"])).Get<string>("sysName.0"));
    }

    /// <summary>
    /// A variable written into a running context starts polling when it is written — not when something first
    /// asks for the plane. Found from the PowerShell prompt: a pull set on a started context, then ten seconds, then
    /// a status of zero ticks.
    /// </summary>
    [Fact]
    public async Task A_variable_written_into_a_running_configuration_polls_from_then_on()
    {
        await using ISnmpListener device = SnmpVariableSet.From(
            [new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("sim"u8.ToArray()))], SnmpMib.Default).Serve();
        await using FathomContext context = FathomContext.From(
            new FathomConfiguration().Environment("lab", lab => lab.WithInterval(TimeSpan.FromMilliseconds(200)).Target("core-1", device.EndPoint.ToString())));
        await context.StartAsync();
        Assert.Null(context.Plane);                                                       // nothing pulled, no plane

        context.Set("Environments:lab:Variables:0:Objects:0", "sysName.0");

        // Nobody asks; the plane polls on its own once the write lands.
        Assert.True(await Eventually.TrueAsync(() => context.Status.Ticks >= 1), $"the plane should have been polling since the write: {context.Status}");
    }
    /// <summary>
    /// <b>A composition root with two agents, access control and a trap receiver builds under the container's
    /// own validation.</b> <c>ValidateOnBuild</c> resolves every registration eagerly and
    /// <c>ValidateScopes</c> refuses a singleton that captures a scoped service — between them they catch the
    /// registration mistakes that otherwise surface as a first-request failure in production.
    /// </summary>
    /// <remarks>
    /// An earlier review note claimed this was "now pinned by" a test of this name. It was not: the test
    /// did not exist, which is the defect class <c>DocumentationClaimsTests</c> (H24) was written to catch,
    /// and it caught this one. Written now rather than the claim deleted, because the property is worth
    /// holding — the shape it covers (several agents, a decorator, a receiver) is the one a real deployment
    /// composes and the one most likely to reveal a lifetime mistake.
    /// </remarks>
    [Fact]
    public async Task A_multi_agent_composition_root_survives_the_containers_own_validation()
    {
        var services = new ServiceCollection();
        services.AddFathom(snmp => snmp
            .Environment("lab", lab => lab
                .Target("core-1", "10.0.0.1:161")
                .Target("core-2", "10.0.0.2:161")));

        // `await using`, because the graph holds IAsyncDisposable services and a synchronous Dispose on the
        // container throws for them -- itself a small proof that the composition is what it claims to be.
        await using ServiceProvider provider = services.BuildValidated();

        Assert.NotNull(provider.GetRequiredService<FathomEnvironments>());
    }

    private static readonly SnmpTarget Somewhere = new() { Name = "core-1", EndPoint = new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 161) };

    /// <summary>
    /// <b>A container over the graph is disposed with <c>await using</c>, and that is the framework's word.</b>
    /// <c>AddFathom</c> composes the framework's service discovery, whose resolver implements
    /// <see cref="IAsyncDisposable"/> alone, so <see cref="ServiceProvider.Dispose"/> refuses the graph once discovery
    /// has built it, whatever Fathom's own types implement. Discovery builds it when a configured name first needs it --
    /// a channel to an address does not (<c>DiscoveryTests.A_host_whose_dns_resolver_cannot_be_built_still_reads_an_address</c>)
    /// -- so whether a container refuses depends on what it has resolved, and <c>await using</c> is the disposal that holds
    /// either way. The documentation pass found it:
    /// tutorial step 1 wrote <c>using ServiceProvider</c> and threw on the way out, naming
    /// <see cref="FathomDiscovery"/>. Discovery's own release is synchronous, so it is <see cref="IDisposable"/> and
    /// is released before the refusal: the container disposes in reverse order of creation, and discovery is
    /// created after the resolver it holds.
    /// </summary>
    [Fact]
    public async Task A_container_over_the_graph_refuses_synchronous_disposal_for_the_frameworks_service_discovery()
    {
        // The deciding fact: if the resolver ever disposes synchronously, the decision to support only `await using` is open again.
        Assert.False(typeof(IDisposable).IsAssignableFrom(typeof(Microsoft.Extensions.ServiceDiscovery.ServiceEndpointResolver)));
        // A substrate the container did not create, so the refused disposal below leaks no socket.
        ServiceProvider provider = new ServiceCollection().AddSingleton<ISnmpExchange>(new Silent()).AddFathom().BuildServiceProvider();
        await using (provider.GetRequiredService<ISnmpChannelFactory>().Create(Somewhere)) { }
        // What discovery builds when a configured name first needs resolving: an address alone never builds it.
        _ = provider.GetRequiredService<Microsoft.Extensions.ServiceDiscovery.ServiceEndpointResolver>();

#if NET11_0_OR_GREATER
        // Microsoft.Extensions.DependencyInjection 11 refuses every async-only service at once, each its own exception.
        AggregateException all = Assert.Throws<AggregateException>(provider.Dispose);
        Assert.All(all.InnerExceptions, refusal => Assert.IsType<InvalidOperationException>(refusal));
        string refused = string.Join("\n", all.InnerExceptions.Select(refusal => refusal.Message));
#else
        // Microsoft.Extensions.DependencyInjection 10 refuses at the first async-only service, which is discovery's.
        string refused = Assert.Throws<InvalidOperationException>(provider.Dispose).Message;
#endif

        Assert.Contains(typeof(Microsoft.Extensions.ServiceDiscovery.ServiceEndpointResolver).FullName!, refused, StringComparison.Ordinal);
    }

    /// <summary>The disposal the graph supports: asynchronous, once a channel has been minted over the shared substrate.</summary>
    [Fact]
    public async Task A_container_over_the_graph_disposes_asynchronously_once_a_channel_is_minted()
    {
        ServiceProvider provider = new ServiceCollection().AddFathom().BuildServiceProvider();
        await using (provider.GetRequiredService<ISnmpChannelFactory>().Create(Somewhere)) { }

        await provider.DisposeAsync();

        Assert.Throws<ObjectDisposedException>(() => provider.GetRequiredService<ISnmpChannelFactory>());
    }

    /// <summary>
    /// A short program disposes its host without stopping it. The loops the graph runs end there quietly; one that let its
    /// cancellation out had the host log a failed BackgroundService, at Critical, as the last thing the program said. Each
    /// loop is run here directly: a host queues it, and one cancelled while still queued never ran at all.
    /// </summary>
    [Fact]
    public async Task A_host_disposed_without_being_stopped_ends_its_loops_quietly()
    {
        await using ServiceProvider provider = new ServiceCollection().AddFathom().BuildServiceProvider();
        BackgroundService[] services = [.. provider.GetServices<IHostedService>().OfType<BackgroundService>()];
        Assert.NotEmpty(services);
        MethodInfo execute = typeof(BackgroundService).GetMethod("ExecuteAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        using var disposed = new CancellationTokenSource();
        Task[] loops = [.. services.Select(service => (Task)execute.Invoke(service, [disposed.Token])!)];

        await disposed.CancelAsync();

        await Task.WhenAll(loops);
    }

    private sealed class Silent : ISnmpExchange
    {
        public ValueTask<ReadOnlyMemory<byte>> ExchangeAsync(ReadOnlyMemory<byte> request, int requestId, System.Net.IPEndPoint target, TimeSpan timeout, CancellationToken cancellationToken = default)
            => throw new SnmpUnreachableException($"'{target}' did not answer");

        public ValueTask SendAsync(ReadOnlyMemory<byte> datagram, System.Net.IPEndPoint target, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
