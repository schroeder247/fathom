// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Diagnostics.Metrics;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Fathom;

/// <summary>Registering AgentX: the master, the subagents, and the <c>Fathom:AgentX</c> section that declares them.</summary>
public static class SnmpAgentXServiceCollectionExtensions
{
    /// <summary>
    /// <b>AgentX for this host</b>: claims <c>Fathom:AgentX</c> and runs what it declares with the host — the master, when it
    /// has one, extending the agent it names; every subagent, serving into its master. <paramref name="configure"/> runs over
    /// what the configuration said, as every options delegate does.
    /// </summary>
    /// <remarks>
    /// The master is <see cref="SnmpAgentXMaster"/> in the container, for its sessions, registrations and notifications; a
    /// subagent is <c>[FromKeyedServices("name")] SnmpAgentXSubagent</c>, for the notifications it sends. Both are
    /// started with the host and stopped with it, closing their sessions on the way out.
    /// </remarks>
    /// <param name="services">The services.</param>
    /// <param name="configure">The master and the subagents, over the configuration's <c>Fathom:AgentX</c>.</param>
    public static IServiceCollection AddSnmpAgentX(this IServiceCollection services, Action<SnmpAgentXOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        // Registered once; every call's words apply, after the configuration's, as every options delegate runs over what
        // the configuration said.
        if (!services.Any(descriptor => descriptor.ServiceType == typeof(AgentXRuntime)))
        {
            services.AddSnmp();

            // The section, strict as the core's is: a wrong key is refused naming it.
            services.AddFathomSection<SnmpAgentXOptions>((section, options) => section.Bind(options, binder => binder.ErrorOnUnknownConfiguration = true))
                .ValidateOnStart();
            services.TryAddEnumerable(ServiceDescriptor.Singleton<IPostConfigureOptions<SnmpAgentXOptions>, AgentXOptionsDefaults>());
            services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<SnmpAgentXOptions>, AgentXOptionsValidation>());
            services.TryAddSingleton<AgentXRuntime>();
            services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, AgentXRuntime>(provider => provider.GetRequiredService<AgentXRuntime>()));
            services.TryAddEnumerable(ServiceDescriptor.Singleton<ISnmpAgentExtension, AgentXRuntime>(provider => provider.GetRequiredService<AgentXRuntime>()));
            services.TryAddSingleton(provider => provider.GetRequiredService<AgentXRuntime>().Master
                ?? throw new InvalidOperationException("no AgentX master is configured: declare one at Fathom:AgentX:Master, or call AddSnmpAgentXMaster"));
            services.TryAddKeyedSingleton<SnmpAgentXSubagent>(KeyedService.AnyKey, (provider, key) => provider.GetRequiredService<AgentXRuntime>().Subagent(key as string ?? string.Empty));

            // Readiness: a subagent that has no session with its master, or a master that is not listening, is said here.
            services.AddHealthChecks().AddCheck<AgentXHealthCheck>(AgentXHealthCheck.Name);
        }
        if (configure is not null) services.Configure(configure);
        return services;
    }

    /// <summary>
    /// <b>This host as an AgentX master</b> — net-snmp's <c>master agentx</c>: subagents connect where
    /// <see cref="SnmpAgentXMasterOptions.Listen"/> says (net-snmp's <c>/var/agentx/master</c> by default), and the subtrees they
    /// register become part of the agent <see cref="SnmpAgentXMasterOptions.Agent"/> names.
    /// </summary>
    /// <param name="services">The services.</param>
    /// <param name="configure">The master's options, over the configuration's <c>Fathom:AgentX:Master</c>.</param>
    public static IServiceCollection AddSnmpAgentXMaster(this IServiceCollection services, Action<SnmpAgentXMasterOptions>? configure = null)
        => services.AddSnmpAgentX(options =>
        {
            SnmpAgentXMasterOptions master = options.Master ??= new SnmpAgentXMasterOptions();
            configure?.Invoke(master);
        });

    /// <summary>
    /// <b>This agent as an AgentX master</b>: the subtrees subagents register become part of its tree, behind its own access
    /// control. <c>services.AddSnmpAgent("main", …).AddVacm(…).AddAgentXMaster()</c>, in any order.
    /// </summary>
    /// <param name="builder">The agent.</param>
    /// <param name="configure">Where subagents connect, and how long they have to answer.</param>
    public static ISnmpAgentBuilder AddAgentXMaster(this ISnmpAgentBuilder builder, Action<SnmpAgentXMasterOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        string name = builder.Name;
        builder.Services.AddSnmpAgentXMaster(master =>
        {
            master.Agent = name;
            configure?.Invoke(master);
        });
        return builder;
    }

    /// <summary>
    /// <b>A subagent</b>: <paramref name="agent"/> served into a master — snmpd, another Fathom — under the subtrees
    /// <paramref name="configure"/> names. What a configuration's <c>Fathom:AgentX:Subagents:&lt;name&gt;</c> declares with a
    /// <c>Serves</c> file, for what only code can hand over.
    /// </summary>
    /// <param name="services">The services.</param>
    /// <param name="name">Its name, under <c>Fathom:AgentX:Subagents</c>.</param>
    /// <param name="agent">What it serves.</param>
    /// <param name="configure">Where the master is and what to register, over the configuration's.</param>
    public static IServiceCollection AddSnmpAgentXSubagent(this IServiceCollection services, string name, Func<IServiceProvider, ISnmpAgent> agent, Action<SnmpAgentXSubagentOptions>? configure = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(agent);
        return services.AddSnmpAgentX(options =>
        {
            if (!options.Subagents.TryGetValue(name, out SnmpAgentXSubagentOptions? subagent))
                options.Subagents[name] = subagent = new SnmpAgentXSubagentOptions();
            subagent.Agent = agent;
            configure?.Invoke(subagent);
        });
    }
}

/// <summary>A master that names no agent extends the only one the configuration declares.</summary>
internal sealed class AgentXOptionsDefaults(IOptionsMonitor<FathomConfiguration> fathom) : IPostConfigureOptions<SnmpAgentXOptions>
{
    public void PostConfigure(string? name, SnmpAgentXOptions options)
    {
        if (options.Master is { Agent: null } master && fathom.CurrentValue.Agents.Keys.ToArray() is [string only])
            master.Agent = only;
    }
}

/// <summary>
/// <c>Fathom:AgentX</c>, checked when the host starts, each failure naming its key: the master's agent and addresses, and
/// each subagent's master, subtrees and what it serves.
/// </summary>
internal sealed class AgentXOptionsValidation(IOptionsMonitor<FathomConfiguration> fathom, IServiceProvider provider) : IValidateOptions<SnmpAgentXOptions>
{
    public ValidateOptionsResult Validate(string? name, SnmpAgentXOptions options)
    {
        var failures = new List<string>();
        if (options.Master is { } master)
        {
            ICollection<string> agents = fathom.CurrentValue.Agents.Keys;
            if (master.Agent is null)
                failures.Add(agents.Count == 0
                    ? "Fathom:AgentX:Master extends an agent, and none is declared: declare one under Fathom:Agents (or AddSnmpAgent)"
                    : $"Fathom:AgentX:Master:Agent must name the agent subagents extend; the agents are {string.Join(", ", agents.Order())}");
            else if (!agents.Contains(master.Agent, StringComparer.OrdinalIgnoreCase))
                failures.Add($"Fathom:AgentX:Master:Agent: no agent is named '{master.Agent}'; the agents are {(agents.Count == 0 ? "none" : string.Join(", ", agents.Order()))}");
            foreach (string address in master.Listen)
                if (!AgentXEndpoint.TryParse(address, out string? error)) failures.Add($"Fathom:AgentX:Master:Listen: {error}");
            if (master.Timeout < TimeSpan.FromSeconds(1) || master.Timeout > TimeSpan.FromSeconds(byte.MaxValue))
                failures.Add($"Fathom:AgentX:Master:Timeout: {master.Timeout} is not 1 to 255 seconds, which is what AgentX carries");
            try
            {
                _ = SnmpAgentXMaster.Permissions(master.SocketPermissions);
            }
            catch (FormatException unreadable)
            {
                failures.Add(unreadable.Message);
            }
            HashSet<string> declared = master.NotificationTargets.Count == 0 ? [] : [.. FathomConfiguration.Settled(fathom.CurrentValue, provider.GetRequiredService<IFathomSecretProtector>()).Select(one => one.Target.Name)];
            foreach (string target in master.NotificationTargets)
                if (!declared.Contains(target, StringComparer.OrdinalIgnoreCase))
                    failures.Add($"Fathom:AgentX:Master:NotificationTargets: no target is named '{target}' (Fathom:Targets)");
        }

        SnmpMib mib = provider.GetService<SnmpMib>() ?? SnmpMib.Default;
        foreach ((string subagent, SnmpAgentXSubagentOptions declared) in options.Subagents)
        {
            string key = $"Fathom:AgentX:Subagents:{subagent}";
            if (declared.Master is { } address && !AgentXEndpoint.TryParse(address, out string? error)) failures.Add($"{key}:Master: {error}");
            if (declared.Subtrees.Count == 0) failures.Add($"{key}:Subtrees: a subagent registers at least one subtree, or serves nothing");
            foreach (string subtree in declared.Subtrees)
                if (!mib.TryResolve(subtree, out Oid oid) || oid.Length == 0) failures.Add($"{key}:Subtrees: '{subtree}' is neither an OID nor a name the MIB knows");
            if (declared.ObjectId is { Length: > 0 } id && !mib.TryResolve(id, out _)) failures.Add($"{key}:ObjectId: '{id}' is neither an OID nor a name the MIB knows");
            if (declared.Priority is < 1 or > byte.MaxValue) failures.Add($"{key}:Priority: {declared.Priority} is not 1 to 255");
            if (declared.Agent is not null && declared.Serves is { Length: > 0 })
                failures.Add($"{key} is given what to serve twice: by code (AddSnmpAgentXSubagent) and by Serves; give one");
            if (declared.Agent is null && declared.Serves is not { Length: > 0 })
                failures.Add($"{key} has nothing to serve: name a saved variable set at {key}:Serves, or supply an agent with AddSnmpAgentXSubagent");
        }
        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}

/// <summary>
/// <b>What <c>Fathom:AgentX</c> declares, running</b>: the master and the subagents, made from the options when the
/// container first needs them, started and stopped with the host — and the extension through which the agent host builds
/// the master into the agent it names.
/// </summary>
internal sealed class AgentXRuntime : IHostedService, ISnmpAgentExtension, IDisposable, IAsyncDisposable
{
    private readonly IServiceProvider _provider;
    private readonly SnmpAgentXOptions _options;
    private readonly Dictionary<string, SnmpAgentXSubagent> _subagents = new(StringComparer.OrdinalIgnoreCase);
    private readonly ILoggerFactory? _loggers;
    private CancellationTokenSource? _forwarding;
    private Task _forwarded = Task.CompletedTask;

    public AgentXRuntime(IServiceProvider provider, IOptions<SnmpAgentXOptions> options, ILoggerFactory? loggers = null, TimeProvider? time = null, IMeterFactory? meters = null)
    {
        _provider = provider;
        _options = options.Value;
        _loggers = loggers;
        if (_options.Master is { } master) Master = new SnmpAgentXMaster(master, time, loggers, meters);

        SnmpMib mib = provider.GetService<SnmpMib>() ?? SnmpMib.Default;
        foreach ((string name, SnmpAgentXSubagentOptions subagent) in _options.Subagents)
        {
            ISnmpAgent agent = subagent.Agent?.Invoke(provider)
                ?? new SnmpAgent(SnmpVariableSet.FromJson(File.ReadAllText(subagent.Serves!), mib));
            _subagents[name] = new SnmpAgentXSubagent(name, agent, subagent, mib, time, loggers, meters)
            {
                Resilience = provider.GetService<Polly.ResiliencePipelineBuilder>(),
            };
        }
    }

    public SnmpAgentXMaster? Master { get; }

    /// <summary>The subagents, by name.</summary>
    public IReadOnlyDictionary<string, SnmpAgentXSubagent> Subagents => _subagents;

    public SnmpAgentXSubagent Subagent(string name)
        => _subagents.TryGetValue(name, out SnmpAgentXSubagent? subagent)
            ? subagent
            : throw new InvalidOperationException(_subagents.Count == 0
                ? $"no AgentX subagent is named '{name}'; none are declared"
                : $"no AgentX subagent is named '{name}'; the subagents are {string.Join(", ", _subagents.Keys.Order())}");

    public ISnmpAgent Extend(string name, ISnmpAgent served) => Master is ISnmpAgentExtension master ? master.Extend(name, served) : served;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (Master is { } master)
        {
            if (_options.Master!.NotificationTargets.Count > 0)
            {
                _forwarding = new CancellationTokenSource();
                _forwarded = ForwardAsync(master, _forwarding.Token);
            }
            await master.StartAsync(cancellationToken).ConfigureAwait(false);
        }
        foreach (SnmpAgentXSubagent subagent in _subagents.Values) await subagent.StartAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        foreach (SnmpAgentXSubagent subagent in _subagents.Values) await subagent.StopAsync(cancellationToken).ConfigureAwait(false);
        if (Master is { } master) await master.StopAsync(cancellationToken).ConfigureAwait(false);
        if (_forwarding is not null) await _forwarding.CancelAsync().ConfigureAwait(false);
        await _forwarded.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    /// <summary>Every notification a subagent sends, on to each manager the master names — net-snmp's trap2sink.</summary>
    private async Task ForwardAsync(SnmpAgentXMaster master, CancellationToken cancellationToken)
    {
        ISnmpChannelFactory channels = _provider.GetRequiredService<ISnmpChannelFactory>();
        ISnmpNotificationSenderFactory senders = _provider.GetRequiredService<ISnmpNotificationSenderFactory>();
        ILogger logger = (_loggers ?? Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance).CreateLogger(AgentXLog.MasterCategory);
        ISnmpNotificationSender[] targets = [.. _options.Master!.NotificationTargets.Select(name => senders.Create(channels.Create(name).Target))];
        await foreach (SnmpNotification notification in master.ReadNotificationsAsync(cancellationToken).ConfigureAwait(false))
        {
            foreach (ISnmpNotificationSender target in targets)
            {
                try
                {
                    await target.SendAsync(notification, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception failure) when (failure is not OperationCanceledException)
                {
                    logger.ForwardFailed(failure, notification.TrapOid.ToString(), target.Target.Name);
                }
            }
        }
    }

    public void Dispose()
    {
        foreach (SnmpAgentXSubagent subagent in _subagents.Values) subagent.Dispose();
        Master?.Dispose();
        _forwarding?.Dispose();
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
