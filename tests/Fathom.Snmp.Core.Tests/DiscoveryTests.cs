// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>Discovered targets.</b> A scope names a service instead of listing targets; the framework's discovery
/// resolves it — here through the <c>Services:</c> section of configuration, the same section every Aspire
/// application uses — and the scope's targets are whatever it resolved to, followed as it changes.
/// </summary>
public sealed class DiscoveryTests : IAsyncLifetime
{
    private ISnmpListener _device = null!;

    public ValueTask InitializeAsync()
    {
        _device = SnmpVariableSet.From(
            [new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("discovered-1"u8.ToArray()))], SnmpMib.Default).Serve();
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync() => await _device.DisposeAsync();

    private string Address => $"127.0.0.1:{_device.EndPoint.Port}";

    private static HostApplicationBuilder Builder(params string[] endpoints)
    {
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        var configuration = new Dictionary<string, string?>
        {
            ["Fathom:Environments:lab:Scopes:dc-a:Discover:Service"] = "snmp://switches",
            ["Fathom:Environments:lab:Scopes:dc-a:Discover:Community"] = "public",
        };
        for (int i = 0; i < endpoints.Length; i++) configuration[$"Services:switches:snmp:{i}"] = endpoints[i];
        builder.Configuration.AddInMemoryCollection(configuration);
        builder.Services.AddFathom();
        return builder;
    }

    private static Task<bool> Until(Func<bool> condition) => Eventually.TrueAsync(condition);

    [Fact]
    public async Task A_scope_that_names_a_service_has_the_targets_the_service_resolves_to_and_reads_through_them()
    {
        HostApplicationBuilder builder = Builder(Address);
        using IHost host = builder.Build();

        await host.StartAsync();                                                           // resolves before it composes

        FathomEnvironments environment = host.Services.GetRequiredService<FathomEnvironments>();
        SnmpTarget target = Assert.Single(environment.Targets.Select(node => node.Target));
        Assert.Equal(Address, target.Name);
        Assert.Equal("public", target.Community.Reveal());
        SnmpVariableSet read = await environment.Targets[Address].Target.Let(t => host.Services.GetRequiredService<ISnmpChannelFactory>().Create(t)).ReadAsync(["sysName.0"]);
        Assert.Equal("discovered-1", read.Get<string>("sysName.0"));
        await host.StopAsync();
    }

    /// <summary>
    /// <b>A host whose DNS resolver cannot be built still reads an address.</b> On a Windows 11 host the framework's DNS
    /// resolver found no server where Windows lists one, and threw "At least one DNS server is required" from its
    /// constructor; discovery took the resolver eagerly, so composing any host built it, and the shipped command line
    /// could not read <c>127.0.0.1:1161</c>. The resolver is discovery's to build when a configured name needs it: a
    /// literal address never does, and a name that cannot be resolved fails as a resolution, logged, leaving its scope
    /// empty and the host running.
    /// </summary>
    [Fact]
    public async Task A_host_whose_dns_resolver_cannot_be_built_still_reads_an_address()
    {
        HostApplicationBuilder builder = Builder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Fathom:Environments:lab:Scopes:dc-b:Targets:0:Address"] = Address,
            ["Fathom:Environments:lab:Scopes:dc-b:Targets:0:Community"] = "public",
        });
        builder.Services.AddSingleton<Microsoft.Extensions.ServiceDiscovery.ServiceEndpointResolver>(
            _ => throw new ArgumentException("At least one DNS server is required. (Parameter 'options')"));
        using IHost host = builder.Build();

        await host.StartAsync();

        FathomEnvironments environment = host.Services.GetRequiredService<FathomEnvironments>();
        SnmpTarget target = Assert.Single(environment.Targets.Select(node => node.Target));       // dc-b's; dc-a discovered nothing
        SnmpVariableSet read = await host.Services.GetRequiredService<ISnmpChannelFactory>().Create(target).ReadAsync(["sysName.0"]);
        Assert.Equal("discovered-1", read.Get<string>("sysName.0"));
        await host.StopAsync();
    }

    /// <summary>The source changes — a second endpoint in the Services section — and the scope follows.</summary>
    [Fact]
    public async Task A_target_that_appears_at_the_source_appears_in_the_scope()
    {
        HostApplicationBuilder builder = Builder(Address);
        using IHost host = builder.Build();
        await host.StartAsync();
        FathomEnvironments environment = host.Services.GetRequiredService<FathomEnvironments>();
        Assert.Single(environment.Targets);

        builder.Configuration["Services:switches:snmp:1"] = "10.0.0.9";
        ((IConfigurationRoot)builder.Configuration).Reload();

        Assert.True(await Until(() => environment.Targets.Count == 2), "the endpoint added at the source should reach the scope");
        Assert.Contains(environment.Targets, target => target.Name == "10.0.0.9");
        await host.StopAsync();
    }

    /// <summary>
    /// A discovered target is a target: the policies shape it and the branches reach it exactly as they reach
    /// a declared one, because both arrive at the same seam. A target nobody wrote down is the case where a
    /// second axis earns its keep, since there was no row to put the fact on.
    /// </summary>
    [Fact]
    public async Task A_discovered_target_is_shaped_by_the_policies_and_watches_the_branches()
    {
        HostApplicationBuilder builder = Builder(Address);
        builder.Configuration["Fathom:Policies:p0:When"] = "In(\"127.0.0.0/8\")";
        builder.Configuration["Fathom:Policies:p0:Set:Community"] = "s3cret";
        builder.Configuration["Fathom:Policies:p0:Set:Retries"] = "4";
        builder.Configuration["Fathom:Environments:lab:Variables:0:OidPrefix"] = "system";
        using IHost host = builder.Build();

        await host.StartAsync();

        FathomEnvironments environment = host.Services.GetRequiredService<FathomEnvironments>();
        IFathomTargetNode discovered = environment.Targets[Address];
        Assert.Equal("s3cret", discovered.Target.Community.Reveal());                      // not the Discover block's "public"
        Assert.Equal(4, discovered.Target.Retries);
        Assert.Equal(["1.3.6.1.2.1.1"], discovered.Variables.Select(branch => branch.Branch.Oid.ToString()));
        await host.StopAsync();
    }

    /// <summary>
    /// <b>A host name is looked up by the operating system</b>, as every program on the machine looks it up -- its hosts
    /// file, its DNS servers -- and not by a resolver of the framework's, which read DNS servers itself and found none on a
    /// Windows host whose server was on one adapter among several. A target addressed by name reads through the address
    /// it resolved to, and a scope that discovers a name has a target per address the name answers.
    /// </summary>
    [Fact]
    public async Task A_host_name_is_looked_up_by_the_operating_system()
    {
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Fathom:Environments:lab:Scopes:named:Targets:0:Name"] = "by-name",
            ["Fathom:Environments:lab:Scopes:named:Targets:0:Address"] = $"localhost:{_device.EndPoint.Port}",
            ["Fathom:Environments:lab:Scopes:named:Targets:0:Community"] = "public",
            ["Fathom:Environments:lab:Scopes:found:Discover:Service"] = "localhost",
        });
        builder.Services.AddFathom();
        using IHost host = builder.Build();
        await host.StartAsync();

        FathomDiscovery discovery = host.Services.GetRequiredService<FathomDiscovery>();
        IReadOnlyList<System.Net.EndPoint> looked = discovery.Endpoints("localhost");
        Assert.Contains(looked, endpoint => endpoint is System.Net.IPEndPoint { Address: var address } && System.Net.IPAddress.IsLoopback(address));
        // In a fixed order, IPv4 first: a server that rotates its records answers no change by it.
        Assert.Equal([.. looked.OfType<System.Net.IPEndPoint>().OrderBy(e => e.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 0 : 1).ThenBy(e => Convert.ToHexString(e.Address.GetAddressBytes()), StringComparer.Ordinal)], looked);
        FathomEnvironments environment = host.Services.GetRequiredService<FathomEnvironments>();
        SnmpVariableSet read = await host.Services.GetRequiredService<ISnmpChannelFactory>().Create(environment.Targets["by-name"].Target).ReadAsync(["sysName.0"]);
        Assert.Equal("discovered-1", read.Get<string>("sysName.0"));
        Assert.Contains(environment.Targets, node => node.Target.TryGetResolvedEndPoint(out System.Net.IPEndPoint? at) && System.Net.IPAddress.IsLoopback(at.Address) && node.Target.Name != "by-name");
        await host.StopAsync();
    }

    /// <summary>
    /// <b>One name in a <c>Services:</c> list that does not resolve leaves the rest.</b> Each listed name is looked up on
    /// its own and stays a target named by that name; the one that has never resolved is left out, and said. Composed, it
    /// failed the tree's composition with it, as its channel looked it up and found nothing: every target went.
    /// </summary>
    [Fact]
    public async Task One_name_in_a_Services_list_that_does_not_resolve_leaves_the_rest()
    {
        string named = $"localhost:{_device.EndPoint.Port}";
        using IHost host = Builder(Address, named, "nonexistent.invalid").Build();
        await host.StartAsync();

        Assert.Equal(2, host.Services.GetRequiredService<FathomDiscovery>().Endpoints("snmp://switches").Count);
        FathomEnvironments environment = host.Services.GetRequiredService<FathomEnvironments>();
        Assert.Equal([Address, named], environment.Targets.Select(node => node.Target.Name).Order(StringComparer.Ordinal));
        SnmpVariableSet read = await host.Services.GetRequiredService<ISnmpChannelFactory>().Create(environment.Targets[named].Target).ReadAsync(["sysName.0"]);
        Assert.Equal("discovered-1", read.Get<string>("sysName.0"));                     // the name, at what it resolved to
        await host.StopAsync();
    }

    /// <summary>A bare hostname is a service of one: passed through as a target by that name.</summary>
    [Fact]
    public void A_hostname_discovers_itself()
    {
        FathomConfiguration configuration = new FathomConfiguration().Environment("lab", lab => lab.Scope("edge", scope => scope.Discover("edge-1.example.invalid", d => d.Community = "ro")));

        Assert.Equal("edge-1.example.invalid", configuration.Environments["lab"].Scopes["edge"].Discover!.Service);
        Assert.Contains("edge-1.example.invalid", FathomDiscovery.Services(configuration));
    }
}

internal static class Let_
{
    public static TResult Let<T, TResult>(this T value, Func<T, TResult> project) => project(value);
}
