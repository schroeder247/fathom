// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;

namespace Fathom;

/// <summary>
/// <b>The corpus, followed.</b> Where the container's <see cref="SnmpMib"/> comes from: folded once from the
/// graph's <c>Mibs</c> words — the embedded standard set, then every directory, file and inline module, then
/// what code added — and folded again when those words change or, with <see cref="SnmpMibOptions.Follow"/>,
/// when a module is written into a directory it names. Each directory word is watched by the framework's
/// <see cref="PhysicalFileProvider"/> under its own glob, the watches composed into one
/// <see cref="CompositeChangeToken"/>, and a change waits <see cref="SnmpMibOptions.Settle"/> of quiet before
/// it is taken, so a burst of writes imports once. A corpus is immutable: <see cref="Current"/> is a value,
/// and a holder of an older one keeps it; <see cref="GetReloadToken"/> says when a newer one exists, which is
/// what the environment follows to compose the tree over the new names.
/// </summary>
/// <remarks>
/// Built lazily, on first ask, so composing a container stays cheap and a missing directory fails where the
/// MIB is first asked for. A re-import that fails leaves the corpus as it was, and says so.
/// </remarks>
public sealed class SnmpMibSource : IDisposable
{
    private readonly IOptionsMonitor<FathomConfiguration> _options;
    private readonly ILogger _logger;
    private readonly TimeProvider _clock;
    private readonly System.Threading.Lock _gate = new();
    private readonly ITimer _settle;
    private readonly IDisposable? _documentChanges;
    private readonly List<PhysicalFileProvider> _providers = [];
    private IDisposable? _watching;
    private CancellationTokenSource _reload = new();
    private SnmpMib? _current;
    private string? _words;
    private int _generation;
    private bool _disposed;

    /// <summary>A source over the graph a container holds.</summary>
    /// <param name="options">The graph; its <c>Mibs</c> words are what is folded.</param>
    /// <param name="loggers">Where imports are said; silent when <see langword="null"/>.</param>
    /// <param name="clock">The clock the settle runs on; the system clock by default.</param>
    public SnmpMibSource(IOptionsMonitor<FathomConfiguration> options, ILoggerFactory? loggers = null, TimeProvider? clock = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = loggers?.CreateLogger("Fathom.Mib") ?? NullLogger.Instance;
        _clock = clock ?? TimeProvider.System;
        _settle = _clock.CreateTimer(_ => Settled(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        // The words changed -- a directory added by a verb, a file edited -- and that is a corpus again, now.
        _documentChanges = options.OnChange(next =>
        {
            if (_current is not null && Words(next.Mibs) != _words) Rebuild();
        });
    }

    /// <summary>The corpus as it stands; built on the first ask.</summary>
    public SnmpMib Current
    {
        get
        {
            if (_current is { } built) return built;
            lock (_gate)
            {
                if (_current is null)
                {
                    SnmpMibOptions? mibs = _options.CurrentValue.Mibs;
                    _current = Build(mibs);
                    _words = Words(mibs);
                    Watch(mibs);
                }

                return _current;
            }
        }
    }

    /// <summary>
    /// The corpus a configuration's words would fold to: the one that stands when they say the same, a new one when they
    /// say something else. One that would not import is the one that stands, as when the change is taken.
    /// </summary>
    /// <param name="mibs">The configuration's <c>Mibs</c> words.</param>
    internal SnmpMib For(SnmpMibOptions? mibs)
    {
        SnmpMib current = Current;
        if (Words(mibs) == _words) return current;
        try { return Build(mibs); }
#pragma warning disable CA1031 // what Rebuild does with the same words, which says so
        catch { return current; }
#pragma warning restore CA1031
    }

    /// <summary>How many times the corpus has been folded; one more each time it follows a change.</summary>
    public int Generation => Volatile.Read(ref _generation);

    /// <summary>A token that fires once, when a newer corpus than the one <see cref="Current"/> held exists.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1024:Use properties where appropriate", Justification = "the framework's shape for a reload token (IConfiguration, IFileProvider), and a new token each ask")]
    public IChangeToken GetReloadToken() => new CancellationChangeToken(_reload.Token);

    /// <summary>
    /// Read every file the <c>Mibs</c> words name again, now, and take the corpus they fold to: for a module edited where
    /// <see cref="SnmpMibOptions.Follow"/> is off. One that will not import leaves <see cref="Current"/> as it was, and says so.
    /// </summary>
    public void Reload()
    {
        _ = Current;
        Rebuild();
    }

    // The timer was made by whoever first asked for the corpus, and would run every import under that caller's span.
    private void Settled()
    {
        using FathomTelemetry.Detached _ = FathomTelemetry.Detach();
        Rebuild();
    }

    // Runs on the settle timer's thread and on the options monitor's change callback, where an exception that
    // escapes ends the process: so reading the graph is inside the guard too, since a graph its validation refuses
    // throws from CurrentValue.
    private void Rebuild()
    {
        CancellationTokenSource previous;
        lock (_gate)
        {
            if (_disposed) return;
            SnmpMibOptions? mibs;
            try
            {
                mibs = _options.CurrentValue.Mibs;
                _current = Build(mibs);
            }
#pragma warning disable CA1031 // a corpus that will not import leaves the one that did in place, and says so
            catch (Exception failure)
#pragma warning restore CA1031
            {
                FathomLog.CorpusReloadFailed(_logger, failure);
                return;
            }

            _words = Words(mibs);
            Watch(mibs);
            Interlocked.Increment(ref _generation);
            previous = _reload;
            _reload = new CancellationTokenSource();
        }

        FathomLog.CorpusReloaded(_logger, _generation, _current.Count);
        previous.Cancel();
        previous.Dispose();
    }

    // Every directory word watched under its own glob, every module file under its name, composed into one
    // token; the token fires once and is re-armed by the framework, and the settle timer takes the change.
    private void Watch(SnmpMibOptions? mibs)
    {
        _watching?.Dispose();
        _watching = null;
        foreach (PhysicalFileProvider provider in _providers) provider.Dispose();
        _providers.Clear();
        if (mibs is not { Follow: true }) return;

        var watches = new List<(PhysicalFileProvider Provider, string Pattern)>();
        foreach (string word in mibs.Searched())
        {
            (string root, string? pattern) = MibDirectoryLoader.Split(word);
            if (Directory.Exists(root)) watches.Add((new PhysicalFileProvider(System.IO.Path.GetFullPath(root)), pattern ?? "**/*"));
        }

        foreach (string file in mibs.Modules)
        {
            string? directory = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(file));
            if (directory is not null && Directory.Exists(directory)) watches.Add((new PhysicalFileProvider(directory), System.IO.Path.GetFileName(file)));
        }

        if (watches.Count == 0) return;
        _providers.AddRange(watches.Select(watch => watch.Provider));
        TimeSpan settle = mibs.Settle > TimeSpan.Zero ? mibs.Settle : TimeSpan.Zero;
        _watching = ChangeToken.OnChange(
            () => new CompositeChangeToken([.. watches.Select(watch => watch.Provider.Watch(watch.Pattern))]),
            () => _settle.Change(settle, Timeout.InfiniteTimeSpan));
    }

    private static MibImportResult Named(string module, MibImportResult imported)
    {
        SmiDiagnostic[] errors = [.. imported.Diagnostics.Where(d => d.Severity == SmiSeverity.Error)];
        return errors.Length == 0
            ? imported
            : throw new InvalidDataException($"the MIB module '{module}' could not be imported: {string.Join("; ", errors.Select(e => e.ToString()))}");
    }

    private SnmpMib Build(SnmpMibOptions? mibs)
    {
        if (mibs is null) return SnmpMib.Default;

        SnmpMib mib = SnmpMib.Default;

        foreach (string directory in mibs.Searched())
            mib = mib.With(MibDirectoryLoader.Load(directory, mib, _logger));

        // A directory is a corpus, and one bad file in it is a diagnostic; a module the configuration names by itself
        // is what was asked for, so one that is not a MIB stops here, naming it, rather than importing nothing.
        foreach (string path in mibs.Modules)
            mib = mib.With(Named(path, SmiImporter.Import([(System.IO.Path.GetFileName(path), File.ReadAllText(path))], mib, _logger)));

        foreach (SnmpInlineModule inline in mibs.Inline)
            mib = mib.With(Named(inline.Name, SmiImporter.Import([(inline.Name, inline.Text)], mib, _logger)));

        // Code last, so a delegate can override or extend anything a file declared.
        foreach (Func<SnmpMib, SnmpMib> configure in mibs.Configure) mib = configure(mib);

        return mib;
    }

    // The words that decide the fold, as one string, so a configuration change that touched none of them
    // (a target added) does not import a corpus again.
    private static string? Words(SnmpMibOptions? mibs)
        => mibs is null ? null : string.Join('\n', [.. mibs.Searched(), "|", .. mibs.Modules, "|", .. mibs.Inline.Select(inline => $"{inline.Name}:{inline.Text.Length}"), "|", mibs.Follow.ToString(), mibs.Settle.ToString()]);

    /// <inheritdoc/>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _documentChanges?.Dispose();
            _watching?.Dispose();
            foreach (PhysicalFileProvider provider in _providers) provider.Dispose();
            _providers.Clear();
            _settle.Dispose();
            _reload.Dispose();
        }
    }
}
