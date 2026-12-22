// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Fathom;

/// <summary>
/// The framework's options factory for the configuration, telling who follows it how each making went. The options
/// monitor makes the configuration once per change and keeps a refusal to itself, so the refusal is heard here: making
/// it a second time to find out doubled the cost of a reload, and binding is what a large configuration's reload costs.
/// </summary>
internal sealed class FathomOptionsFactory(
    IEnumerable<IConfigureOptions<FathomConfiguration>> setups,
    IEnumerable<IPostConfigureOptions<FathomConfiguration>> postConfigures,
    IEnumerable<IValidateOptions<FathomConfiguration>> validations) : IOptionsFactory<FathomConfiguration>
{
    private readonly OptionsFactory<FathomConfiguration> _factory = new(setups, postConfigures, validations);
    private Action<Exception?>? _made;

    /// <inheritdoc />
    public FathomConfiguration Create(string name)
    {
        try
        {
            FathomConfiguration made = _factory.Create(name);
            _made?.Invoke(null);
            return made;
        }
        catch (Exception refused) when (refused is OptionsValidationException or InvalidOperationException or FormatException or ArgumentException)
        {
            _made?.Invoke(refused);
            throw;
        }
    }

    /// <summary>
    /// Say what the options refuse from here on: a refusal is event 1027 naming the key, as the context's own layer says
    /// it; the tree keeps the last good configuration. One file edit raises its token twice, so a reason is said once
    /// until the configuration changes to another (or validates again: 1028).
    /// </summary>
    /// <param name="loggers">Where to say it; silent when <see langword="null"/>.</param>
    /// <returns>Ends the saying.</returns>
    public IDisposable SayRefusals(ILoggerFactory? loggers)
    {
        ILogger log = loggers?.CreateLogger("Fathom.Configuration") ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
        string? said = null;
        _made += Say;
        return new Subscription(() => _made -= Say);

        void Say(Exception? refused)
        {
            string? before = Interlocked.Exchange(ref said, refused?.Message);
            if (string.Equals(before, refused?.Message, StringComparison.Ordinal)) return;
            if (refused is null) FathomLog.ConfigurationChangeTaken(log);
            else FathomLog.ConfigurationChangeRefused(log, refused.Message);
        }
    }

    private sealed class Subscription(Action end) : IDisposable
    {
        public void Dispose() => end();
    }
}
