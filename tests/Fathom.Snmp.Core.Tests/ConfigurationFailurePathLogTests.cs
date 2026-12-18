// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Runtime.CompilerServices;
using Fathom.Mibs;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.ServiceDiscovery;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>Every <c>Warning</c> and <c>Error</c> the configuration plane can log, driven and asserted by its id.</b>
/// The sibling of <see cref="FailurePathLogTests"/>: where that one drives datagrams, this one drives the
/// composed tree — a read that fails mid-stream, a device that will not identify, a configuration that will not
/// recompose, a corpus that will not reload, a name that will not resolve, a sink that throws.
/// </summary>
/// <remarks>
/// Each failure is produced by the surface the operator would produce it with — a channel that refuses, a
/// directory that is not there — never by calling the log method. <c>EventIdCoverageTests</c> states the
/// rule these satisfy.
/// </remarks>
public sealed class ConfigurationFailurePathLogTests
{
    private static (FakeLogCollector Log, ILoggerFactory Loggers) Logging()
    {
        var provider = new FakeLoggerProvider();
        return (provider.Collector, new LoggerFactory([provider]));
    }

    private static Task<bool> Until(Func<bool> condition) => Eventually.TrueAsync(condition);

    private static IConfigurationSection Section(string json)
        => new ConfigurationBuilder().AddJsonStream(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json))).Build().GetSection("Fathom");

    /// <summary>A channel that refuses every read, the way an unreachable device does.</summary>
    private sealed class Refusing(SnmpTarget target) : ISnmpQueryable
    {
        public async IAsyncEnumerable<SnmpVariableSample> GetAsync(
            IReadOnlyList<SnmpObjectReference> objects, [EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.Yield();
            throw new SnmpUnreachableException($"'{target.Name}' is not answering");
#pragma warning disable CS0162 // the iterator needs a yield to be one; the throw above is the whole body
            yield break;
#pragma warning restore CS0162
        }

        public IAsyncEnumerable<SnmpVariableSample> WalkAsync(SnmpObjectReference root, CancellationToken ct = default) => GetAsync([root], ct);
    }

    private const string Lab = """
    { "Fathom": { "Environments": { "lab": { "Targets": [ { "Name": "core-1", "Address": "10.0.0.1" } ] } } } }
    """;

    /// <summary>
    /// <b>1002.</b> A read that fails part-way through is said against the node that was reading, with the
    /// verb, what it asked for, and how many samples it had already yielded — the read is observed, so the
    /// count is the truth about how far it got rather than zero. Read through the environment, the failure is also
    /// the environment's answer for that target (PHILOSOPHY-APPLIED §7.3), where it used to end the read.
    /// </summary>
    [Fact]
    public async Task A_read_that_fails_is_logged_against_the_node_that_was_reading()
    {
        (FakeLogCollector log, ILoggerFactory loggers) = Logging();
        await using FathomEnvironments lab = FathomConfiguration.Build(Section(Lab), channels: t => new Refusing(t), loggers: loggers);

        List<SnmpVariableSample> read = await lab.GetAsync(["sysName.0"]).ToListAsync();

        Assert.IsType<SnmpUnreachableException>(Assert.Single(read).Failure);
        Assert.Contains(log.GetSnapshot(), r => r.Id.Id == 1002);
        Assert.Contains(log.GetSnapshot(), r => r.Id.Id == 1002 && r.Exception is SnmpUnreachableException);
    }

    /// <summary>
    /// <b>1021.</b> A device that will not answer the identification read is named and skipped; identify
    /// returns the count of the ones that did, so one silent device does not fail the sweep.
    /// </summary>
    [Fact]
    public async Task A_device_that_will_not_identify_is_logged_and_the_sweep_completes()
    {
        (FakeLogCollector log, ILoggerFactory loggers) = Logging();
        await using FathomEnvironments lab = FathomConfiguration.Build(Section(Lab), channels: t => new Refusing(t), loggers: loggers);

        int identified = await lab.IdentifyAsync();

        Assert.Equal(0, identified);
        Assert.Contains(log.GetSnapshot(), r => r.Id.Id == 1021);
    }

    /// <summary>
    /// <b>1009.</b> A configuration that will not compose leaves the tree exactly as it was, and says so with the
    /// node's name and the reason — a live reconfiguration must never be able to empty a running tree.
    /// </summary>
    [Fact]
    public async Task A_configuration_that_will_not_recompose_is_logged_and_the_running_tree_stands()
    {
        (FakeLogCollector log, ILoggerFactory loggers) = Logging();
        await using FathomEnvironments lab = FathomConfiguration.Build(Section(Lab), channels: t => new Refusing(t), loggers: loggers);
        string[] before = [.. lab.Targets.Select(target => target.Name)];

        // Pulls an object no module defines, which is what composition refuses.
        var refused = new FathomConfiguration()
            .Environment("lab", environment => environment.Target("core-1", "10.0.0.1"));
        refused.Environments["lab"].Variable("noSuchObjectAnywhere");                         // a name the MIB cannot resolve
        lab.Reconcile(refused);

        Assert.Contains(log.GetSnapshot(), r => r.Id.Id == 1009);
        Assert.Equal(before, lab.Targets.Select(target => target.Name));
    }

    /// <summary>
    /// <b>1014.</b> A corpus that will not import leaves the one that did in place, and says so. The first
    /// fold must succeed for there to be a corpus at all; this is the reload after it.
    /// </summary>
    [Fact]
    public void A_corpus_that_will_not_reload_is_logged_and_the_one_that_imported_stands()
    {
        (FakeLogCollector log, ILoggerFactory loggers) = Logging();
        var options = new Monitor(new FathomConfiguration
        {
            Mibs = new SnmpMibOptions(),                          // the default corpus, which always folds
        });
        using var source = new SnmpMibSource(options, loggers);

        SnmpMib imported = source.Current;                       // the fold that must succeed
        int generation = source.Generation;

        options.Set(new FathomConfiguration
        {
            Mibs = new SnmpMibOptions { Directories = { Path.Combine(Path.GetTempPath(), $"fathom-absent-{Guid.NewGuid():N}") } },
        });

        Assert.Contains(log.GetSnapshot(), r => r.Id.Id == 1014);
        Assert.Same(imported, source.Current);                   // and the corpus that imported is still the corpus
        Assert.Equal(generation, source.Generation);
    }

    /// <summary>
    /// <b>1014, from a refused graph.</b> A configuration its validation refuses throws from
    /// <see cref="Microsoft.Extensions.Options.IOptionsMonitor{TOptions}.CurrentValue"/>, and the corpus rebuilds on a
    /// timer's thread when a followed MIB file changes -- where an exception ends the process. A graph that will not
    /// read is a corpus that will not import: said, and the one that did stands.
    /// </summary>
    [Fact]
    public void A_corpus_whose_graph_is_refused_is_logged_and_the_one_that_imported_stands()
    {
        (FakeLogCollector log, ILoggerFactory loggers) = Logging();
        var options = new Monitor(new FathomConfiguration { Mibs = new SnmpMibOptions() });
        using var source = new SnmpMibSource(options, loggers);
        SnmpMib imported = source.Current;

        options.Refuse(
            new FathomConfiguration { Mibs = new SnmpMibOptions { Directories = { "vendor" } } },
            new Microsoft.Extensions.Options.OptionsValidationException(string.Empty, typeof(FathomConfiguration), ["Environments:lab:Timeout: no unit"]));

        Assert.Contains(log.GetSnapshot(), r => r.Id.Id == 1014 && r.Exception is Microsoft.Extensions.Options.OptionsValidationException);
        Assert.Same(imported, source.Current);
    }

    /// <summary>An options monitor a test can change, which is what a reload is to everything downstream of it.</summary>
    private sealed class Monitor(FathomConfiguration initial) : Microsoft.Extensions.Options.IOptionsMonitor<FathomConfiguration>
    {
        private readonly List<Action<FathomConfiguration, string?>> _listeners = [];

        private Exception? _refused;
        private FathomConfiguration _current = initial;

        public FathomConfiguration CurrentValue => _refused is { } refused ? throw refused : _current;

        public FathomConfiguration Get(string? name) => CurrentValue;

        public IDisposable OnChange(Action<FathomConfiguration, string?> listener)
        {
            _listeners.Add(listener);
            return new Unsubscribe(() => _listeners.Remove(listener));
        }

        public void Set(FathomConfiguration next)
        {
            (_current, _refused) = (next, null);
            foreach (Action<FathomConfiguration, string?> listener in _listeners.ToArray()) listener(next, null);
        }

        // A graph the validation refuses: the change is announced, and reading the value throws, as OptionsMonitor's does.
        public void Refuse(FathomConfiguration next, Exception why)
        {
            _refused = why;
            foreach (Action<FathomConfiguration, string?> listener in _listeners.ToArray()) listener(next, null);
        }

        private sealed class Unsubscribe(Action stop) : IDisposable
        {
            public void Dispose() => stop();
        }
    }

    /// <summary>
    /// <b>1012.</b> A name that will not resolve leaves the endpoints discovery last knew in place, and says
    /// so with the service it was resolving — one dead name must not empty a tree of live ones.
    /// </summary>
    [Fact]
    public async Task A_service_that_will_not_resolve_is_logged_and_the_last_endpoints_stand()
    {
        (FakeLogCollector log, ILoggerFactory loggers) = Logging();
        ServiceProvider services = new ServiceCollection()
            .AddServiceDiscoveryCore(discovery => discovery.AllowAllSchemes = true)
            .AddSingleton<IServiceEndpointProviderFactory, Unresolvable>()
            .Configure<FathomConfiguration>(configuration => configuration
                .Environment("lab", environment => environment.Target("core-1", "core-1.invalid")))
            .BuildServiceProvider();
        await using (services)
        {
            using var discovery = new FathomDiscovery(
                services.GetRequiredService<ServiceEndpointResolver>(),
                services.GetRequiredService<IOptionsMonitor<FathomConfiguration>>(),
                loggers);

            await discovery.RefreshAsync(CancellationToken.None);

            Assert.Contains(log.GetSnapshot(), r => r.Id.Id == 1012);
            Assert.Empty(discovery.Endpoints("core-1.invalid"));
        }
    }

    /// <summary>
    /// <b>A burst of changes is one refresh, and one after it.</b> A Wi-Fi reconnect raises several address changes and
    /// an editor saves several times; each started its own resolution of every name, over the top of the last. Ten
    /// changes while a refresh runs are answered by the one refresh after it.
    /// </summary>
    [Fact]
    public async Task A_burst_of_changes_while_discovery_refreshes_is_one_refresh_after_it()
    {
        using var options = new HeldOptions();
        ServiceProvider services = new ServiceCollection().AddServiceDiscoveryCore().BuildServiceProvider();
        await using (services)
        {
            using var discovery = new FathomDiscovery(services.GetRequiredService<ServiceEndpointResolver>(), options);

            options.Change();                                                                  // the first refresh, held in its read
            await options.Reading.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            for (int i = 0; i < 10; i++) options.Change();
            options.Release();

            Assert.True(await Eventually.TrueAsync(() => options.Reads >= 2), "the burst should be answered by a refresh after the first");
            await Task.Delay(200, TestContext.Current.CancellationToken);                      // and by that one alone
            Assert.Equal(2, options.Reads);
        }
    }

    /// <summary>A configuration whose first read waits to be released, and whose changes the test raises.</summary>
    private sealed class HeldOptions : IOptionsMonitor<FathomConfiguration>, IDisposable
    {
        private readonly ManualResetEventSlim _released = new();
        private readonly List<Action<FathomConfiguration, string?>> _listeners = [];
        private int _reads;

        public TaskCompletionSource Reading { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Reads => Volatile.Read(ref _reads);

        public FathomConfiguration CurrentValue
        {
            get
            {
                if (Interlocked.Increment(ref _reads) == 1)
                {
                    Reading.TrySetResult();
                    _released.Wait(TimeSpan.FromSeconds(10));
                }

                return new FathomConfiguration();
            }
        }

        public FathomConfiguration Get(string? name) => CurrentValue;

        public IDisposable? OnChange(Action<FathomConfiguration, string?> listener)
        {
            _listeners.Add(listener);
            return null;
        }

        public void Change()
        {
            foreach (Action<FathomConfiguration, string?> listener in _listeners) listener(new FathomConfiguration(), Options.DefaultName);
        }

        public void Release() => _released.Set();

        public void Dispose() => _released.Dispose();
    }

    /// <summary>A resolver seam whose provider refuses, which is what a name nothing can answer looks like.</summary>
    private sealed class Unresolvable : IServiceEndpointProviderFactory
    {
        public bool TryCreateProvider(ServiceEndpointQuery query, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out IServiceEndpointProvider? provider)
        {
            provider = new Refuses(query);
            return true;
        }

        private sealed class Refuses(ServiceEndpointQuery query) : IServiceEndpointProvider
        {
            public ValueTask PopulateAsync(IServiceEndpointBuilder endpoints, CancellationToken cancellationToken)
                => throw new InvalidOperationException($"nothing can answer '{query.ServiceName}'");

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    /// <summary>
    /// <b>1024.</b> A sink that throws is that sink's failure, said with its name and its kind; the plane and
    /// every other sink carry on. A sink is a consumer of the data plane, not a partner in it.
    /// </summary>
    [Fact]
    public async Task A_sink_that_throws_is_logged_by_name_and_the_plane_carries_on()
    {
        await using ISnmpListener agent = SnmpVariableSet.From(new SnmpV2Mib.SystemGroup { SysName = "core-1" }).Serve();
        await using FathomContext context = FathomContext.From(
            new FathomConfiguration()
                .Environment("lab", lab => lab.Target("core-1", agent.EndPoint.ToString()))
                .Environment("lab", e => e.Variable("sysName.0", v => v.WithInterval(TimeSpan.FromSeconds(10))))
                .Watch("system", w => w.WithSinks("breaking"))
                .Sink("breaking", s => s.WithKind("breaking")),
            services =>
            {
                services.AddFakeLogging();
                services.AddFathomSink<BreakingSink>();
            });
        var log = context.Services.GetRequiredService<FakeLogCollector>();

        await context.StartAsync();

        Assert.True(await Until(() => log.GetSnapshot().Any(r => r.Id.Id == 1024)));
        Assert.Contains(log.GetSnapshot(), r => r.Id.Id == 1024 && r.Exception is InvalidOperationException);
        Assert.NotNull(context.Plane);                                  // the plane is not the sink's to end
    }

    /// <summary>
    /// <b>1024, again.</b> A sink whose own deadline passes -- an HTTP sink's <see cref="HttpClient"/> timing out throws
    /// <see cref="TaskCanceledException"/> -- has failed, and is said; it was not stopped, because nothing stopped it.
    /// Taking every cancellation for a stop ended such a sink with no word at all.
    /// </summary>
    [Fact]
    public async Task A_sink_whose_own_deadline_passes_has_failed_and_is_said()
    {
        await using ISnmpListener agent = SnmpVariableSet.From(new SnmpV2Mib.SystemGroup { SysName = "core-1" }).Serve();
        await using FathomContext context = FathomContext.From(
            new FathomConfiguration()
                .Environment("lab", lab => lab.Target("core-1", agent.EndPoint.ToString()))
                .Environment("lab", e => e.Variable("sysName.0", v => v.WithInterval(TimeSpan.FromSeconds(10))))
                .Watch("system", w => w.WithSinks("webhook"))
                .Sink("webhook", s => s.WithKind("timing-out")),
            services =>
            {
                services.AddFakeLogging();
                services.AddFathomSink<TimingOutSink>();
            });
        var log = context.Services.GetRequiredService<FakeLogCollector>();

        await context.StartAsync();

        Assert.True(await Until(() => log.GetSnapshot().Any(r => r.Id.Id == 1024)));
        Assert.Contains(log.GetSnapshot(), r => r.Id.Id == 1024 && r.Exception is TaskCanceledException);
    }

    /// <summary>
    /// <b>1026.</b> A changed configuration whose sinks will not compose is refused whole and said; the sinks that
    /// were running keep running. At start the same refusal is thrown — a host must not come up half-configured
    /// — so this is stated over a live write, which is the only way the refusal is survivable.
    /// </summary>
    [Fact]
    public async Task A_changed_configuration_whose_sinks_will_not_compose_is_logged_and_the_running_sinks_stand()
    {
        await using ISnmpListener agent = SnmpVariableSet.From(new SnmpV2Mib.SystemGroup { SysName = "core-1" }).Serve();
        await using FathomContext context = FathomContext.From(
            new FathomConfiguration()
                .Environment("lab", lab => lab.Target("core-1", agent.EndPoint.ToString()))
                .Environment("lab", e => e.Variable("sysName.0", v => v.WithInterval(TimeSpan.FromSeconds(10))))
                .Watch("system", w => w.WithSinks("names"))
                .Sink("names", s => s.WithKind("log")),
            services => services.AddFakeLogging());
        var log = context.Services.GetRequiredService<FakeLogCollector>();

        await context.StartAsync();
        Assert.True(await Until(() => log.GetSnapshot().Any(r => r.Id.Id == 1025)));     // the sink that started

        context.Set("Sinks:names:Kind", "warehouse");                             // a kind nobody registered

        Assert.True(await Until(() => log.GetSnapshot().Any(r => r.Id.Id == 1026)));
        Assert.Contains(log.GetSnapshot(), r => r.Id.Id == 1026 && r.Exception is InvalidOperationException);
    }

    /// <summary>A sink whose request outlives its own timeout, as an HTTP sink's does when the far end hangs.</summary>
    private sealed class TimingOutSink(string name, FathomSinkOptions options) : IFathomSink, IFathomSinkKind
    {
        public static string Kind => "timing-out";

        public Task RunAsync(IAsyncEnumerable<SnmpVariableSample> samples, CancellationToken cancellationToken)
            => throw new TaskCanceledException($"the sink '{name}' ({options.Kind}) timed out waiting for its endpoint");
    }

    /// <summary>A sink that fails the moment it is fed, which is the shape of a sink whose store is gone.</summary>
    private sealed class BreakingSink(string name, FathomSinkOptions options) : IFathomSink, IFathomSinkKind
    {
        public static string Kind => "breaking";

        public Task RunAsync(IAsyncEnumerable<SnmpVariableSample> samples, CancellationToken cancellationToken)
            => throw new InvalidOperationException($"the sink '{name}' ({options.Kind}) has nowhere to write");
    }
}
