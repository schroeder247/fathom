// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Collections.Concurrent;
using System.Net;
using Fathom.Snmp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Fathom;

/// <summary>
/// Binds the agents a deployment declared, by name.
/// </summary>
/// <remarks>
/// Like a receiver and unlike a channel, an agent owns a bound socket, so each name is bound once and
/// shared: a second bind would fail, or worse succeed and split the requests between two agents answering
/// from different state.
/// </remarks>
public interface ISnmpAgentHostFactory : IAsyncDisposable
{
    /// <summary>The listener a registered agent name describes, binding it on first use.</summary>
    /// <param name="name">The agent's name.</param>
    ISnmpListener Create(string name);
}

internal sealed class SnmpAgentHostFactory(
    IServiceProvider provider,
    IOptionsMonitor<FathomConfiguration> options,
    ISnmpCodec codec,
    ILoggerFactory? loggers = null) : ISnmpAgentHostFactory
{
    private readonly ConcurrentDictionary<string, ISnmpListener> _bound = new(StringComparer.OrdinalIgnoreCase);

    public ISnmpListener Create(string name)
    {
        ArgumentNullException.ThrowIfNull(name);

        IDictionary<string, SnmpAgentOptions> declared = options.CurrentValue.Agents;

        if (!declared.TryGetValue(name, out SnmpAgentOptions? agent))
            throw new InvalidOperationException(
                declared.Count == 0
                    ? $"no agent named '{name}' is registered; none are"
                    : $"no agent named '{name}' is registered; the registered names are "
                      + string.Join(", ", declared.Keys.Order()));

        return _bound.GetOrAdd(name, key => Bind(key, agent));
    }

    // A Serves file is one an administrator edits: what is wrong with it names the agent and the file beside the key, so
    // with several agents serving captures the file is found by reading, not by trying each.
    private static SnmpVariableSet Served(string name, string path, SnmpMib? mib)
    {
        try
        {
            return SnmpVariableSet.FromJson(File.ReadAllText(path), mib);
        }
        catch (FormatException refused)
        {
            throw new FormatException($"agent '{name}' cannot serve {path}: {refused.Message}", refused);
        }
    }

    private UdpSnmpListener Bind(string name, SnmpAgentOptions options)
    {
        // Port 0 means "any free port" for a bind, the same as for a receiver -- and 161 is the RFC 3417
        // default when an operator wrote only an address.
        IPEndPoint bind = IPEndPoint.TryParse(options.Bind, out IPEndPoint? literal)
            ? (options.Bind.Contains(':', StringComparison.Ordinal) ? literal : new IPEndPoint(literal.Address, 161))
            : new IPEndPoint(SnmpAddress.ResolveHost(options.Bind), 161);

        // What it serves: what code supplied, or the saved variable set the configuration names. One or the
        // other -- both would leave a reader guessing which one answers.
        if (options.Agent is not null && options.Serves is { Length: > 0 })
            throw new InvalidOperationException(
                $"agent '{name}' is given what to serve twice: by code (AddSnmpAgent) and by Fathom:Agents:{name}:Serves; give one");
        ISnmpAgent agent = options.Agent?.Invoke(provider)
            ?? (options.Serves is { Length: > 0 } serves
                ? new SnmpAgent(Served(name, serves, provider.GetService<SnmpMib>()))
                : throw new InvalidOperationException(
                    $"agent '{name}' has nothing to serve: name a saved variable set at Fathom:Agents:{name}:Serves "
                    + "(a file SnmpVariableSet.ToJson wrote), or supply what it serves in code with AddSnmpAgent."));

        // What the container extends it with (ISnmpAgentExtension: AgentX's master, whose subagents' subtrees become part
        // of this tree), before any decorator -- so the VACM, communities and write grants below cover those subtrees too.
        foreach (ISnmpAgentExtension extension in provider.GetServices<ISnmpAgentExtension>())
            agent = extension.Extend(name, agent);

        // What the builder added (AddVacm, AddDecorator), in registration order -- inside the community check
        // below, so nothing it adds sees a request the agent's community would have refused.
        foreach (Func<IServiceProvider, ISnmpAgent, ISnmpAgent> decorate in options.Decorators)
            agent = decorate(provider, agent);

        // The configuration's community words are a decorator over whatever code supplied, because the inner
        // agent arrives already built and cannot be told afterwards. Community was declared, documented as
        // "who may read it", marked [Secret] -- and read by nothing, so an operator who set it got an agent
        // anyone could read (AgentCompositionTests). A credential that does nothing is worse than none.
        if (options.Communities.Count > 0 || options.Community is not null)
            agent = new SnmpNetworkCommunities(
                agent,
                new Dictionary<string, string>(options.Communities, StringComparer.Ordinal),
                options.Community);

        // The write grants sit outermost: a request carrying the write community, or from a write user, is
        // granted the write view and vetted, so the read-community check beneath hands it on.
        if (options.WriteCommunity is not null || options.WriteCommunities.Count > 0 || options.WriteUsers.Count > 0)
            agent = new SnmpWriteGrants(
                agent,
                options.WriteCommunity,
                options.WriteUsers,
                new Dictionary<string, string>(options.WriteCommunities, StringComparer.Ordinal),
                [.. options.Communities.Keys]);

        return new UdpSnmpListener(
            agent,
            bind,
            codec,
            new SnmpListenerOptions { Concurrency = options.Concurrency ?? Environment.ProcessorCount },
            loggers?.CreateLogger($"Fathom.Agent.{name}"),
            Usm(name, options));
    }

    /// <summary>
    /// <b>The v3 half of an agent.</b> Whatever store the host registered holds the identities — the configuration's
    /// own security section, a directory, a keyring — and this is the engine that verifies against them. A host
    /// that registered no store, or whose store is empty, serves v1 and v2c and answers nothing in v3.
    /// </summary>
    private UsmEngine? Usm(string name, SnmpAgentOptions options)
    {
        if (provider.GetService<IUsmUserStore>() is not { } store || store.GetUsers().Count == 0) return null;

        // Stable or nothing: an engine ID minted afresh on every start makes every client re-discover and
        // throws away every localised key, which looks like an intermittent authentication failure.
        // The identity travels as one value, and either word gives it a real count: incremented and fsynced by
        // FromFile under a cross-process lock, at every start. An EngineIdFile alone mints the ID there once
        // and keeps both; an EngineId is that ID with its count kept in the EngineIdFile beside it, or, with
        // none, in the engine's own file under the process's state directory. Never a count that begins again
        // with the process: RFC 3414 §3.2 (7a) judges a request by boots and time, so an engine restarted at
        // the same boots accepts a captured request once its new clock is back within 150 s of the capture.
        // No identity configured: serve v1 and v2c, and say how to serve v3. The users a configuration declares are
        // as often the manager's (the credentials it polls with) as an agent's, so their presence alone is no
        // request to serve v3 -- refusing to start was what a configuration with v3 targets and a v2c simulator got.
        if (options.EngineId is not { Length: > 0 } && options.EngineIdFile is not { Length: > 0 })
        {
            loggers?.CreateLogger($"Fathom.Agent.{name}").NoEngineIdentity(name);
            return null;
        }

        SnmpEngineIdentity identity = options.EngineId is { Length: > 0 } engineId
            ? SnmpConfiguredEngine.Start($"Fathom:Agents:{name}", engineId, options.EngineIdFile)
            : SnmpEngineIdentity.FromFile(options.EngineIdFile!, options.Enterprise ?? DocumentationEnterprise);

        var engine = new UsmEngine(identity, store);
        // The counts an operator reads (G11): declared "for an operator's read" and, until now, with no reader.
        provider.GetService<FathomMetrics>()?.Observe(name, engine);
        return engine;
    }

    // The number the documentation's examples use; an organisation with its own says so in Enterprise.
    private const uint DocumentationEnterprise = 99999;

    public async ValueTask DisposeAsync()
    {
        foreach (ISnmpListener listener in _bound.Values) await listener.DisposeAsync().ConfigureAwait(false);
        _bound.Clear();
    }
}

/// <summary>
/// The identity a configuration's <c>EngineId</c> describes, for an agent and for a receiver alike: that ID,
/// and a boots count that outlives the process.
/// </summary>
internal static class SnmpConfiguredEngine
{
    /// <summary>
    /// This run's identity for an engine whose ID the configuration gives: the start is counted in the
    /// <c>EngineIdFile</c> beside it or, with none, in the engine's own file under the process's state
    /// directory (<see cref="SnmpEngineIdentity.StateFile"/>). An engine whose count cannot be kept does not
    /// start: serving v3 at a count that begins again with the process is the replay RFC 3414 §2.2 keeps
    /// the count to prevent, and it would look, from here, like working.
    /// </summary>
    /// <param name="section">The configuration section that declares the engine, for the message a failure carries.</param>
    /// <param name="engineId">The configured engine ID, as hex.</param>
    /// <param name="file">The configured state file, when there is one.</param>
    /// <param name="timeProvider">The clock the engine's time is counted on; the system clock if null.</param>
    /// <exception cref="InvalidOperationException">The count could not be read or written where it is kept.</exception>
    public static SnmpEngineIdentity Start(string section, string engineId, string? file, TimeProvider? timeProvider = null)
    {
        byte[] id = Convert.FromHexString(engineId.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? engineId[2..] : engineId);
        try
        {
            return SnmpEngineIdentity.FromFile(file is { Length: > 0 } ? file : SnmpEngineIdentity.StateFile(id), id, timeProvider);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException(
                $"{section}: the snmpEngineBoots count of EngineId {engineId} could not be kept ({failure.Message}). "
                + "RFC 3414 §2.2 requires the count in non-volatile storage, because an engine that restarts at the same "
                + "count accepts a captured request again. Name a file this process can write, on storage that survives "
                + $"it, at {section}:EngineIdFile.", failure);
        }
    }
}
