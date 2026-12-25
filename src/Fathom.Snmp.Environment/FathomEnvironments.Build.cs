// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Fathom;

public sealed partial class FathomEnvironments
{
    /// <summary>Build the tree a config section describes.</summary>
    /// <param name="section">The configuration root.</param>
    /// <param name="mib">How names resolve; the standard corpus by default.</param>
    /// <param name="channels">
    /// How a target becomes something readable. Defaults to a real <see cref="SnmpChannel"/> over
    /// <paramref name="exchange"/>; a test or a simulator substitutes here. Called once per target the tree
    /// composes, and the tree owns what it returns: the root disposes it when reconciliation drops the target and
    /// when the root itself is disposed, so return a fresh source per call, as a factory mints one.
    /// </param>
    /// <param name="exchange">The substrate the default channels sit on.</param>
    /// <param name="clock">The clock the tree polls by; the system clock by default.</param>
    /// <param name="loggers">Where the tree logs, each node under its own path; silent when <see langword="null"/>.</param>
    /// <param name="secrets">What opens an <c>enc.v1.</c> secret; without one, a config that holds one is refused.</param>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "ownership transfers to the returned root, which disposes it; the analyzer cannot follow it through the channel factory")]
    public static FathomEnvironments Build(
        IConfiguration section,
        SnmpMib? mib = null,
        Func<SnmpTarget, ISnmpQueryable>? channels = null,
        ISnmpExchange? exchange = null,
        TimeProvider? clock = null,
        ILoggerFactory? loggers = null,
        IFathomSecretProtector? secrets = null)
    {
        ArgumentNullException.ThrowIfNull(section);
        mib ??= SnmpMib.Default;

        // A substrate this method creates is one this method must see closed. A channel deliberately never
        // disposes the exchange beneath it -- one socket set serves every target -- so without an owner at
        // the root, `await using` on the root would release the tree and leak the sockets.
        SnmpEngine? engine = null;
        Func<SnmpTarget, FathomTargetResilience, string, ISnmpQueryable> reach;
        if (channels is null)
        {
            // The process's engine in small: one dispatcher, so a v3 target gets the USM channel, and one pipeline per
            // target's words, as a host's engine gives them.
            engine = new SnmpEngine(exchange, time: clock);   // sockets of its own when none were handed in, closed with the tree
            reach = (target, resilience, _) => engine.CreateChannel(target, resilience).WithMib(mib);
        }
        else
        {
            reach = (target, _, _) => channels(target);
        }

        FathomEnvironments root = FathomEnvironmentComposition.Compose(FathomConfig.Bind(section), mib, reach, clock, loggers, section, secrets: secrets);
        if (engine is not null) root.Own(engine);
        // The tree follows its config the way everything that follows it does: through the framework's own
        // IOptionsMonitor<FathomConfig>. A host's container makes one; here, with no container, this makes one over
        // the section, so there is one way a change arrives and nothing follows a reload token of its own.
        var followed = new OptionsMonitor<FathomConfig>(new Bound(section), [new ConfigurationChangeTokenSource<FathomConfig>(section)], new OptionsCache<FathomConfig>());
        root.Follow(followed);
        root.Following(followed);                                                          // closed with the tree
        return root;
    }

    // The section bound as the graph, which is what an options factory is; a change that does not bind leaves the last
    // one that did in force, as a host's factory does (FathomOptionsFactory), and the tree says what was refused.
    private sealed class Bound(IConfiguration section) : IOptionsFactory<FathomConfig>
    {
        private FathomConfig? _good;

        public FathomConfig Create(string name)
        {
            try
            {
                return _good = FathomConfig.Bind(section);
            }
            catch (Exception refused) when (_good is not null && refused is InvalidOperationException or FormatException or ArgumentException)
            {
                return _good!;
            }
        }
    }
}
