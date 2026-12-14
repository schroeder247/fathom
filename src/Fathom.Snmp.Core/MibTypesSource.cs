// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;

namespace Fathom;

/// <summary>
/// <b>The modules known as types, following the configuration</b> -- what <see cref="SnmpMibSource"/> is for names.
/// <see cref="Current"/> is the <see cref="MibTypes"/> composed from the <c>Mibs</c> section as it is now; when the
/// name corpus reloads (a MIB file edited, a directory added) or a word only types read changes (<c>Assemblies</c>,
/// <c>TrustedKeys</c>, <c>Compile</c>), it is composed again -- compiling what became stale, with a compiler -- and
/// swapped in whole, and the previous set's collectible load contexts are unloaded.
/// </summary>
/// <remarks>
/// A value already read keeps working: a <see cref="MibTypes"/> is immutable, and the types an object was made from
/// stay loaded while anything references them. What changes is what the next reader gets, as with
/// <see cref="SnmpMibSource.Current"/>. A composition that throws leaves the set that worked in place, and says so.
/// </remarks>
public sealed class MibTypesSource : IDisposable
{
    private readonly IOptionsMonitor<FathomConfiguration> _options;
    private readonly IMibAssemblyCompiler? _compiler;
    private readonly ILogger _logger;
    private readonly System.Threading.Lock _gate = new();
    private readonly IDisposable _configurationChanges;
    private readonly IDisposable _corpusChanges;
    private CancellationTokenSource _reload = new();
    private MibTypes? _current;
    private string? _words;
    private int _generation;
    private bool _disposed;

    /// <summary>Follow <paramref name="options"/>' <c>Mibs</c> section, and <paramref name="names"/>' reloads.</summary>
    /// <param name="options">The configuration.</param>
    /// <param name="names">The name corpus, whose reloads mean the MIB text changed.</param>
    /// <param name="compiler">Compiles what is missing or stale, when the host has one.</param>
    /// <param name="loggers">Where the compositions are said.</param>
    public MibTypesSource(IOptionsMonitor<FathomConfiguration> options, SnmpMibSource names, IMibAssemblyCompiler? compiler = null, ILoggerFactory? loggers = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        ArgumentNullException.ThrowIfNull(names);
        _compiler = compiler;
        _logger = loggers?.CreateLogger("Fathom.Mib") ?? NullLogger.Instance;
        _configurationChanges = options.OnChange(next =>
        {
            if (_current is not null && Words(next.Mibs) != _words) Recompose();
        })!;
        _corpusChanges = ChangeToken.OnChange(names.GetReloadToken, () =>
        {
            if (_current is not null) Recompose();
        });
    }

    /// <summary>The modules known as types now: composed on first ask, and again whenever the section or its MIB text changes.</summary>
    public MibTypes Current
    {
        get
        {
            if (_current is { } composed) return composed;
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_current is null)
                {
                    SnmpMibOptions? mibs = _options.CurrentValue.Mibs;
                    _current = MibTypes.Compose(mibs, _compiler, _logger);
                    _words = Words(mibs);
                }

                return _current;
            }
        }
    }

    /// <summary>How many times the set has been composed again since the first.</summary>
    public int Generation => Volatile.Read(ref _generation);

    /// <summary>A token that fires when <see cref="Current"/> is replaced: the framework's reload shape, a new token each ask.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1024:Use properties where appropriate", Justification = "the framework's shape for a reload token (IConfiguration, IFileProvider), and a new token each ask")]
    public IChangeToken GetReloadToken() => new CancellationChangeToken(_reload.Token);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "The composed set is handed to _current, which this source owns and disposes when it is replaced or disposed.")]
    private void Recompose()
    {
        SnmpMibOptions? mibs;
        MibTypes? previous;
        CancellationTokenSource fired;
        lock (_gate)
        {
            if (_disposed) return;
            MibTypes next;
            // Reading the section is inside the guard too: a reload into a configuration that does not validate throws
            // from CurrentValue, and that must leave the working set in place, not escape a change callback.
            try
            {
                mibs = _options.CurrentValue.Mibs;
                next = MibTypes.Compose(mibs, _compiler, _logger);
            }
#pragma warning disable CA1031 // a set that will not compose leaves the one that did in place, and says so
            catch (Exception failure)
#pragma warning restore CA1031
            {
                MibAssemblyLog.RecomposeFailed(_logger, failure);
                return;
            }

            previous = _current;
            _current = next;
            _words = Words(mibs);
            Interlocked.Increment(ref _generation);
            fired = _reload;
            _reload = new CancellationTokenSource();
        }

        if (_logger.IsEnabled(LogLevel.Information)) MibAssemblyLog.Recomposed(_logger, Generation, _current.Count);
        previous?.Dispose();                                                               // the old contexts unload once nothing holds their types
        fired.Cancel();
        fired.Dispose();
    }

    // The words that decide the set, as one string: a configuration change that touched none of them composes nothing.
    private static string? Words(SnmpMibOptions? mibs)
        => mibs is null ? null : string.Join('\n', [.. mibs.Modules, "|", .. mibs.Searched(), "|", .. mibs.Assemblies, "|", .. mibs.TrustedKeys, "|", mibs.Compile.ToString()]);

    /// <inheritdoc/>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }

        _configurationChanges.Dispose();
        _corpusChanges.Dispose();
        _current?.Dispose();
        _reload.Dispose();
    }
}
