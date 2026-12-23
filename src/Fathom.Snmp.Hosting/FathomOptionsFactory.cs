// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Fathom;

/// <summary>
/// <b>The config in force</b>: the framework's options factory for the config, keeping the last one that
/// bound and validated. The options monitor makes the config once per change and, when a change does not
/// validate, has already dropped the good value: every reader of <c>CurrentValue</c> would then throw until the file is
/// fixed, so one typo in a reload stopped every injected channel and client in the process (design review DI-01).
/// Here a change that is refused is said (event 1027) and answered with the config it would have replaced; one
/// that validates again is said too (1028). The first making has nothing to fall back on and throws, as a host that
/// starts on an invalid config should.
/// </summary>
/// <remarks>
/// It is the factory, not a second monitor, because the monitor is where every reader already reads: the keyed
/// channels, the channel factory, the agents and receivers, the tree and the health check all get the last good
/// config with no word of their own. Safe from any thread; makings are the monitor's, one per change.
/// </remarks>
internal sealed class FathomOptionsFactory(
    IEnumerable<IConfigureOptions<FathomConfig>> setups,
    IEnumerable<IPostConfigureOptions<FathomConfig>> postConfigures,
    IEnumerable<IValidateOptions<FathomConfig>> validations,
    IServiceProvider services) : IOptionsFactory<FathomConfig>
{
    private readonly OptionsFactory<FathomConfig> _factory = new(setups, postConfigures, validations);
    // The log is asked for when there is something to say, not when this is made: the host's logging reads the
    // config for its own filters, so asking here would be the config waiting on itself.
    private ILogger? _log;
    private readonly ConcurrentDictionary<string, FathomConfig> _good = new(StringComparer.Ordinal);
    private Exception? _refused;
    private string? _said;

    /// <summary>Why the latest change was not taken, or <see langword="null"/> while the config in force is the one written.</summary>
    public Exception? Refused => Volatile.Read(ref _refused);

    /// <inheritdoc />
    public FathomConfig Create(string name)
    {
        try
        {
            FathomConfig made = _factory.Create(name);
            _good[name] = made;
            Say(null);
            return made;
        }
        catch (Exception refused) when (refused is OptionsValidationException or InvalidOperationException or FormatException or ArgumentException)
        {
            if (!_good.TryGetValue(name, out FathomConfig? last)) throw;
            Say(refused);
            return last;
        }
    }

    // One file edit raises its token twice, so a reason is said once until the config changes to another, or validates again.
    private void Say(Exception? refused)
    {
        Volatile.Write(ref _refused, refused);
        string? before = Interlocked.Exchange(ref _said, refused?.Message);
        if (string.Equals(before, refused?.Message, StringComparison.Ordinal)) return;
        if (before is null && refused is null) return;                                       // the first making, and every one while nothing was refused
        ILogger log = _log ??= (services.GetService(typeof(ILoggerFactory)) as ILoggerFactory)?.CreateLogger("Fathom.Configuration") ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
        if (refused is null) FathomLog.ConfigurationChangeTaken(log);
        else FathomLog.ConfigurationChangeRefused(log, refused.Message);
    }
}
