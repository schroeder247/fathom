// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Fathom;

/// <summary>
/// <b>Fathom on a host an application builds, with a context of its own.</b> <c>services.AddFathom()</c> binds the host's
/// <c>Fathom</c> configuration as the host layers it; <c>builder.AddFathom()</c> also lays the context's writable layer
/// over it and registers the <see cref="FathomContext"/> over the built host, borrowed — so the API's configuration
/// write, a shell attached to the host, and code holding the context write one configuration, through one provider
/// (docs/SERVER-DESIGN.md §13).
/// </summary>
public static class FathomHostApplicationBuilderExtensions
{
    /// <summary>
    /// Add the SDK to the host over its own <c>Fathom</c> configuration, writable through the context over the host
    /// (<see cref="FathomContext.Over"/>), which this registers as a service; the host's configuration is followed from
    /// the host's start. The layer is over the configuration as the host is built: a source the builder gains after this
    /// call is beneath it too.
    /// </summary>
    /// <remarks>
    /// The writable layer is not added to the host's own configuration, which layers key by key: a list's keys are its
    /// indices, so one target written over two would leave the second. It sits in a configuration of Fathom's own over the
    /// host's <c>Fathom</c> section — the layering <see cref="FathomContext.From(IConfiguration, Action{IServiceCollection}?)"/>
    /// gives a followed file — and the SDK binds from that: a list written replaces the host's whole, and a change to the
    /// host's configuration that would not validate leaves the last good one live, said as event 1027. The context, the
    /// keyed <c>[FromKeyedServices("Fathom")] IConfiguration</c> and every part of the SDK read the layered whole.
    /// </remarks>
    /// <param name="builder">The host's builder: <c>HostApplicationBuilder</c>, <c>WebApplicationBuilder</c>.</param>
    /// <param name="mib">What shapes the MIB corpus beyond what the configuration declares.</param>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "the container owns the configuration and disposes it with the host -- registered through a factory, which is what the container disposes")]
    public static IHostApplicationBuilder AddFathom(this IHostApplicationBuilder builder, Func<SnmpMib, SnmpMib>? mib = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var writable = new FathomConfigurationSource();
        var configuration = new ConfigurationManager();
        configuration.Sources.Add(new FathomLayeredSource(builder.Configuration.GetSection(FathomConfiguration.Section), writable, builder.Configuration as IConfigurationRoot));
        configuration.Sources.Add(writable);

        // Owned by the container through a factory, so disposing the host ends its following of the host's configuration.
        builder.Services.TryAddKeyedSingleton<IConfiguration>(FathomConfiguration.Section, (_, _) => configuration);
        builder.Services.AddFathom(configuration, mib).AddSnmpNotificationSender();
        builder.Services.TryAddSingleton(provider => FathomContext.Over(provider.GetRequiredService<IHost>()));
        // The accessor the API writes through is the context, structurally: no start order can leave it empty.
        builder.Services.TryAddSingleton(provider => new FathomContextAccessor { Context = provider.GetRequiredService<FathomContext>() });
        builder.Services.AddHostedService<FathomConfigurationFollowing>();
        return builder;
    }

    // The host's own configuration followed from before the host starts anything, not from whenever something first
    // asks for the context: a change is validated with the sections the host's parts claim, and a refused one is said
    // (event 1027). StartingAsync is the host's hook for "before every StartAsync" -- the server's included.
    private sealed class FathomConfigurationFollowing(FathomContext context) : IHostedLifecycleService
    {
        public Task StartingAsync(CancellationToken cancellationToken)
        {
            context.Follow();
            return Task.CompletedTask;
        }

        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
