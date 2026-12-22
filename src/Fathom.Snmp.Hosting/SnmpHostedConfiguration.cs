// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Fathom;

/// <summary>
/// <b>What the configuration declares runs with the host: the devices' half.</b> Registered by <c>AddSnmp</c>: when
/// the host starts, the configuration's MIB assemblies are loaded, every <c>Discover</c> is resolved, every agent the
/// <c>agents</c> section declares is bound and every receiver the <c>receivers</c> section declares is opened — without
/// anyone resolving them first. An agent written into the running configuration serves then; one changed is bound
/// again, one removed is closed.
/// </summary>
/// <remarks>
/// The agents and receivers are the factories' to dispose, with the container. The tree's half, when there is a tree,
/// is registered after this one and so starts after it, over what discovery found.
/// </remarks>
internal sealed class SnmpHostedConfiguration(
    IOptionsMonitor<FathomConfiguration> options,
    ISnmpAgentHostFactory agents,
    ISnmpNotificationReceiverFactory receivers,
    FathomDiscovery discovery,
    IServiceProvider services) : IHostedService, IDisposable
{
    private IDisposable? _following;

    /// <inheritdoc/>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        FathomConfiguration configuration = options.CurrentValue;
        // The configuration's MIB assemblies are checked, compiled when a compiler is registered and stale, and loaded
        // with the host, so a started host's modules are types and a compile's cost is paid at start, not at a first read.
        _ = services.GetService<MibTypesSource>()?.Current;
        // Discovered targets are resolved before anything asks for a device, so a started host has them.
        await discovery.RefreshAsync(cancellationToken).ConfigureAwait(false);

        foreach (string name in configuration.Agents.Keys) agents.Create(name);
        foreach (string name in configuration.Receivers.Keys) receivers.Create(name);
        // Both follow the configuration in force from here on: a change opens, reopens and closes what it describes.
        _following = options.OnChange(next =>
        {
            (agents as IFathomFollowing)?.Follow(next);
            (receivers as IFathomFollowing)?.Follow(next);
        });
    }

    /// <inheritdoc/>
    public Task StopAsync(CancellationToken cancellationToken)
    {
        Dispose();
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _following?.Dispose();
        _following = null;
    }
}
