// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom;
using Fathom.Mibs;
using Fathom.Samples.Cookbook;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

// Three agents served in this process: the recipes read real SNMP over loopback UDP.
await using ISnmpListener core1 = Serve("core-1", 17161, interfaces: 2);
await using ISnmpListener core2 = Serve("core-2", 17162, interfaces: 3);
await using ISnmpListener edge1 = Serve("edge-1", 17163, interfaces: 1);

Recipe("1. Compose the environment in code");
await using ServiceProvider services = ComposeInCode();
#region compose-in-code-environment
FathomEnvironment environment = services.GetRequiredService<FathomEnvironments>()["lab"];
#endregion
foreach (IFathomScope scope in environment.Scopes)
    Print($"{scope.Name}: {string.Join(", ", scope.Targets.Select(t => t.Name))}");

// Each configuring recipe's region is a function of its own, marked, so the YAML its page shows is held to it.
[ConfigurationExample("compose-in-code")]
static ServiceProvider ComposeInCode()
{
    #region compose-in-code
    ServiceProvider services = new ServiceCollection()
        .AddLogging(logging => logging.AddSimpleConsole(console => console.SingleLine = true).SetMinimumLevel(LogLevel.Warning))
        .AddFathom(snmp => snmp.Environments.Add("lab", lab => lab
            .Scope("dc-a", dc => dc
                .WithInterval(TimeSpan.FromSeconds(1))                                  // dc-a polls every second
                .Variable("system")
                .Variable("ifTable", v => v.WithInterval(TimeSpan.FromMilliseconds(500)))
                .Target("core-1", "127.0.0.1:17161", t => t.WithCommunity("public"))
                .Target("core-2", "127.0.0.1:17162", t => t.WithCommunity("public")))
            .Scope("dc-b", dc => dc
                .Target("edge-1", "127.0.0.1:17163", t => t.WithCommunity("public")))))
        .AddSnmpNotificationSender()
        .BuildServiceProvider();
    #endregion
    return services;
}

Recipe("2. Or from a configuration: the same tree, bound from YAML");
#region compose-from-yaml
IConfiguration yaml = new ConfigurationBuilder()
    .SetBasePath(AppContext.BaseDirectory)
    .AddYamlFile("fathom.yaml")
    .Build();

await using ServiceProvider fromFile = new ServiceCollection()
    .AddFathom(yaml)
    .BuildServiceProvider();

FathomEnvironment documented = fromFile.GetRequiredService<FathomEnvironments>()["lab"];
#endregion
foreach (IFathomScope scope in documented.Scopes)
    Print($"{scope.Name}: interval {(scope.PollOverrides?.Interval is { } interval ? $"{interval.TotalSeconds} s" : "inherited")}, targets {string.Join(", ", scope.Targets.Select(t => t.Name))}");

Recipe("3. Read one value by name");
#region read-one-value
IFathomTargetNode core = environment.Scopes["dc-a"]["core-1"];
SnmpVariableSet read = await core.ReadAsync(["sysName", "sysUpTime"]);
string name = read.Get<string>("sysName");
#endregion
Print($"sysName.0 = {name}; sysUpTime.0 = {read["sysUpTime"]}");

Recipe("4. Read across everything beneath a node — one verb, stamped with where each answer came from");
#region read-across-the-environment
await foreach (SnmpVariableSample sample in environment.GetAsync(["sysName"]))
    Print($"{sample.Scope}/{sample.Target}: {sample.Value}");
#endregion

Recipe("5. Narrow the set with Where and indexers; every verb stays on the result");
#region narrow-with-where
IFathomScope cores = environment.Where(target => target.Name.StartsWith("core", StringComparison.Ordinal));
await foreach (SnmpVariableSample sample in cores.GetAsync(["sysDescr"]))
    Print($"{sample.Target}: {sample.Value}");

IFathomTargetNode edge = environment.Scopes["dc-b"]["edge-1"];
#endregion
Print($"edge-1 by indexer: {edge.Target.EndPoint}");

Recipe("6. Walk a subtree, then async LINQ over it");
#region walk-with-linq
await foreach (var group in environment.Scopes["dc-a"].WalkAsync("ifTable").GroupBy(sample => sample.Target))
    Print($"{group.Key}: {group.Count()} cells in ifTable");

int up = await core.WalkAsync("ifOperStatus").CountAsync(sample => sample.Value.As<int>() == 1);
#endregion
Print($"core-1 interfaces up: {up}");

Recipe("7. Snapshot a branch into a value set; diff two of them");
#region snapshot-and-diff
SnmpVariableSet before = await core.SnapshotAsync("system");
SnmpVariableSet other = await environment.Scopes["dc-a"]["core-2"].SnapshotAsync("system");
SnmpVariableDiff diff = before.Diff(other);
#endregion
foreach (SnmpVariableDelta change in diff.Changed) Print(change.ToString());

Recipe("8. A table is rows; a row type binds itself");
#region table-and-typed-rows
SnmpTable table = await core.TableAsync("ifTable");
Print($"{table.Name}: {table.Count} rows; first ifDescr = {table[0]["ifDescr"].As<string>()}");

IReadOnlyList<Interface> interfaces = await core.TableAsync<Interface>();
#endregion
foreach (Interface port in interfaces) Print($"{port.Description}: {port.InOctets} octets in, {(port.Up ? "up" : "down")}");

Recipe("9. Snapshot every target at once, indexed by name");
#region snapshot-all
SnmpVariableSetCollection systems = await environment.SnapshotAsync("system");
#endregion
Print($"{systems.Count} sets; core-2 sysName.0 = {systems["core-2"].Get<string>("sysName")}");

Recipe("10. Observe: the plan refines through scope, target and branch; each leaf polls on its own heartbeat");
#region observe
var plan = new FathomPollPlan(["sysName", "sysUpTime", "ifInOctets.1", "ifOperStatus.1"], TimeSpan.FromSeconds(2));
await using FathomMonitor monitor = environment.Observe(plan);

Print($"{monitor.Leaves} leaves polling");
await foreach (SnmpVariableSample sample in monitor.Take(8))
    Print($"{sample.Scope}/{sample.Target} {sample.Object.Name} = {sample.Value} at {sample.At:ss.fff}");
#endregion

Recipe("11. Current is the latest sample of every object, with or without a reader");
#region current
foreach (SnmpVariableSample sample in monitor.Current.OrderBy(sample => sample.Target).ThenBy(sample => sample.Object.Oid))
    Print($"{sample.Scope}/{sample.Target} {sample.Object.Name} = {sample.Value}");
#endregion

Recipe("12. Async LINQ over the live stream");
#region live-linq
await foreach (SnmpVariableSample sample in monitor
    .Where(sample => sample.Scope == "dc-a" && sample.Object.Name.StartsWith("ifInOctets", StringComparison.Ordinal))
    .Take(3))
    Print($"{sample.Target}: {sample.Object.Name} = {sample.Value}");
#endregion

Recipe("13. Two consumers of one node are two polls: each gets the whole stream");
#region two-consumers
await using FathomMonitor first = core.Observe(new FathomPollPlan(["sysUpTime"], TimeSpan.FromSeconds(1)));
await using FathomMonitor second = core.Observe(new FathomPollPlan(["sysUpTime"], TimeSpan.FromSeconds(1)));

int seenByFirst = await first.Take(2).CountAsync();
int seenBySecond = await second.Take(2).CountAsync();
#endregion
Print($"first saw {seenByFirst}, second saw {seenBySecond}");

Recipe("14. All the way down: a target's branches by what they cover; observing one polls it alone");
#region variables
ISnmpVariableScope counters = core.Variables["ifInOctets.1"];                     // the ifTable branch: it covers that object
Print($"{counters.Branch.Name} covers ifInOctets.1; core-1 pulls {string.Join(", ", core.Variables.Select(b => b.Branch.Name))}");

await using FathomMonitor onlyCounters = counters.Observe(new FathomPollPlan(["ifInOctets.1", "sysName"], TimeSpan.FromSeconds(1)));
Print($"{onlyCounters.Leaves} leaf; the plan's sysName is outside the branch and is not asked for");
await foreach (SnmpVariableSample sample in onlyCounters.Take(2))
    Print($"{sample.Object.Name} = {sample.Value}");
#endregion

Recipe("15. A decorated environment is still an environment: WithNames keeps Scopes, indexers and Where");
// (Names on the way OUT need no decoration: the channel deserializes every sample with its MIB on reception.)
#region with-names
IFathomEnvironment named = environment.WithNames(SnmpMib.Default);
await foreach (SnmpVariableSample sample in named.Scopes["dc-b"]["edge-1"].GetAsync(["sysName", "ifNumber"]))
    Print($"{sample.Target}: {sample}");
#endregion

Recipe("16. Decorators refuse what a channel must not do");
#region decorators
ISnmpChannelFactory channels = services.GetRequiredService<ISnmpChannelFactory>();
ISnmpChannel readOnly = channels.Create(core.Target).AsReadOnly();
try
{
    await foreach (SnmpVariableSample _ in readOnly.SetAsync([new Varbind(SnmpV2Mib.SysName.Instance.ToOid(), SnmpValue.OctetString("renamed"))])) { }
}
catch (SnmpRefusedException refused)
{
    Print($"write refused: {refused.Message}");
}

ISnmpChannel confined = channels.Create(core.Target).WithinSubtree("system");
try
{
    await foreach (SnmpVariableSample _ in confined.WalkAsync("ifTable")) { }
}
catch (SnmpRefusedException refused)
{
    Print($"walk refused: {refused.Message}");
}
#endregion

Recipe("17. Logging by composition: Logged wraps any tier and follows navigation");
#region logged
using ILoggerFactory loggers = LoggerFactory.Create(logging => logging
    .AddSimpleConsole(console => { console.SingleLine = true; console.TimestampFormat = null; })
    .SetMinimumLevel(LogLevel.Debug));
IFathomEnvironment logged = environment.Logged(loggers.CreateLogger("cookbook"));
await foreach (SnmpVariableSample _ in logged.Scopes["dc-a"]["core-1"].GetAsync(["sysName"])) { }
#endregion
loggers.Dispose();

Recipe("18. Send a trap and receive it");
#region traps
await using var receiver = new UdpSnmpNotificationReceiver(new IPEndPoint(IPAddress.Loopback, 0));
ISnmpNotificationSender sender = services.GetRequiredService<ISnmpNotificationSenderFactory>()
    .Create(new SnmpTarget { Name = "manager", EndPoint = receiver.EndPoint });

Oid linkDown = SnmpMib.Default["linkDown"].Oid;
await SnmpNotifications.Trap(linkDown, sender)
    .Add(IfMib.IfIndex.Instance(7).ToOid(), SnmpValue.Integer(7))
    .SendAsync();

await foreach (SnmpNotification trap in receiver)
{
    Print($"{SnmpMib.Default.Describe(trap.TrapOid)} from {trap.Source}: {string.Join(", ", trap.Varbinds.Select(v => $"{SnmpMib.Default.Describe(v.Oid)} = {v.Value}"))}");
    break;
}
#endregion

Recipe("19. Serve a snapshot as an agent of its own — a proxy in two lines");
#region serve-a-snapshot
SnmpVariableSet snapshot = await core.SnapshotAsync("system");
await using ISnmpListener proxy = snapshot.Serve(new IPEndPoint(IPAddress.Loopback, 17170), community: "public");

ISnmpChannel viaProxy = channels.Create(new SnmpTarget { Name = "proxy", EndPoint = proxy.EndPoint });
SnmpVariableSet proxied = await viaProxy.ReadAsync(["sysName"]);
#endregion
Print($"through the proxy: sysName.0 = {proxied.Get<string>("sysName")}");

Recipe("20. Above the environment: a plane over any observation — windows, and a detector as a Select");
#region data-plane
await using var plane = new FathomDataPlane(environment, new FathomPollPlan(["ifInOctets.1", "ifOperStatus.1"], TimeSpan.FromMilliseconds(500)));

await foreach (SnmpVariableSampleBatch window in plane.Windows(TimeSpan.FromSeconds(1)).Take(2))
    Print($"{window}: {string.Join("; ", window.Targets.Select(t => $"{t} " + string.Join(", ", window.For(t).Entries)))}");

// An anomaly detector is a function of a sample; ML.NET's PredictionEngine.Predict slots in here unchanged.
Func<SnmpVariableSample, double> score = sample => sample.Object.Name.StartsWith("ifInOctets", StringComparison.Ordinal) ? sample.Value.As<uint>() / 20000.0 : 0;
await foreach (var alert in plane
    .Select(sample => (sample, score: score(sample)))
    .Where(scored => scored.score > 0.9)
    .Take(2))
    Print($"anomaly {alert.score:0.00}: {alert.sample.Environment}/{alert.sample.Scope}/{alert.sample.Target} {alert.sample}");
#endregion

Recipe("21. The integration point: the data plane over the configuration's watch; every consumer plugs into the same poll");
await using ServiceProvider hosted = IntegrationPoint();
#region integration-point
FathomDataPlane shared = hosted.GetRequiredService<FathomDataPlane>();                // the same instance for every consumer

Task console = Task.Run(async () =>                                              // a cmdlet: filter and print
{
    await foreach (SnmpVariableSample sample in shared.Where(s => s.Object.Name.StartsWith("ifInOctets", StringComparison.Ordinal)).Take(2))
        Print($"console  {sample.Target} {sample}");
});
Task sink = Task.Run(async () =>                                                 // a metrics sink: windows
{
    await foreach (SnmpVariableSampleBatch window in shared.Windows(TimeSpan.FromSeconds(1)).Take(1))
        Print($"sink     {window}");
});
await Task.WhenAll(console, sink);
Print($"{shared.Leaves} polls served both consumers; readers now: {shared.Readers}");

// A presentation layer -- a cmdlet's -Where, an HTTP query string, an alert rule -- hands the hub text.
await foreach (SnmpVariableSample sample in shared.Where("Object.Name == \"ifInOctets.1\" && Value.ToInt64() > 18161").Take(1))
    Print($"filtered {sample.Target} {sample}");
#endregion

[ConfigurationExample("integration-point-configuration")]
static ServiceProvider IntegrationPoint()
{
    #region integration-point-configuration
    ServiceProvider hosted = new ServiceCollection()
        .AddFathom(snmp =>
        {
            snmp.Environments.Add("lab", lab => lab
                .Variable("sysUpTime", v => v.WithObjects("ifInOctets.1").WithInterval(TimeSpan.FromMilliseconds(500)))   // what every target pulls
                .Scope("dc-a", dc => dc
                    .Target("core-1", "127.0.0.1:17161", t => t.WithCommunity("public"))
                    .Target("core-2", "127.0.0.1:17162", t => t.WithCommunity("public"))));
        })
        .BuildServiceProvider();
    #endregion
    return hosted;
}

Recipe("22. The proxy: the plane served — one twin per target on its own socket; managers read twins, devices see one poll");
#region proxy
await using SnmpServedTwins proxies = shared.Serve();                              // fed by the plane for as long as it runs
await Task.WhenAll(proxies.WhenServedAsync("core-1"), proxies.WhenServedAsync("core-2"));   // each bound when its target first reports

ISnmpChannel viaTwin = channels.Create(new SnmpTarget { Name = "core-1 (proxy)", EndPoint = proxies.EndPoints["core-1"] });
SnmpVariableSet throughTwin = await viaTwin.ReadAsync(["ifInOctets.1", "sysUpTime"]);
#endregion
Print($"{proxies.Count} twins served; core-1's proxy at {proxies.EndPoints["core-1"]} answers ifInOctets.1 = {throughTwin["ifInOctets.1"]}");

Recipe("23. The simulator: history pushed into a twin, and the twin standing as a target's channel inside an environment");
#region simulator
SnmpVariableSample[] yesterday =
[
    new(SnmpV2Mib.SysName.Instance.ToOid(), SnmpValue.OctetString("core-9"), DateTimeOffset.UtcNow.AddDays(-1)) { Target = "core-9" },
    new(IfMib.IfInOctets.Instance(1).ToOid(), SnmpValue.Counter32(31337), DateTimeOffset.UtcNow.AddDays(-1)) { Target = "core-9" },
];
await using var twin = new SnmpTwin(new SnmpTarget { Name = "core-9", EndPoint = SnmpAddress.Parse("10.0.0.9") });
await twin.WriteAsync(yesterday.ToAsyncEnumerable());                              // a store's ReadAsync feeds it the same way

await using var core9 = new FathomTargetNode(twin.Target, twin);                     // the twin is core-9's channel
await using var replayed = new FathomEnvironment([FathomScope.Of("archive", [core9])], name: "yesterday");
await foreach (SnmpVariableSample sample in replayed.GetAsync(["sysName", "ifInOctets.1"]))
    Print($"{sample.Environment}/{sample.Scope}/{sample.Target} {sample} (from {sample.At:yyyy-MM-dd})");
#endregion

Recipe("24. Logging policy is a word at a level: the level for a subtree, the wire at Trace for one target; a rule on the data is the plane's");
await using (ServiceProvider policed = LoggingPolicy())
{
    #region logging-policy-plane
    await policed.GetRequiredService<FathomDataPlane>().Take(2).ToListAsync();                          // the hosted plane applies the configuration's rule
    #endregion
}                                                                                                      // disposed here, so the console flushes before the next recipe

[ConfigurationExample("logging-policy")]
static ServiceProvider LoggingPolicy()
{
    #region logging-policy
    ServiceProvider policed = new ServiceCollection()
        .AddLogging(logging => logging.AddSimpleConsole(console => { console.SingleLine = true; console.TimestampFormat = null; }).SetMinimumLevel(LogLevel.Warning))
        .AddFathom(snmp =>
        {
            snmp.Environments.Add("lab", lab => lab
                .Variable("ifOperStatus.1", v => v.WithInterval(TimeSpan.FromMilliseconds(500)))
                .Scope("dc-a", dc => dc
                .WithLogging(l => l.WithLevel(LogLevel.Information))                                       // dc-a's reads, polls and wire at Information
                .Target("core-1", "127.0.0.1:17161", t => t.WithCommunity("public"))
                .Target("edge-9", "127.0.0.1:17163", t => t
                    .WithCommunity("public")
                    .WithLogging(l => l.WithKind(FathomLogKind.Wire, LogLevel.Trace)))));                   // this one target: every PDU and varbind
            snmp.Watches.Add("ports", w => w
                .Rule("Object.Name == \"ifOperStatus.1\" && Value.ToInt64() == 2", LogLevel.Warning, "port 1 is down"));
        })
        .BuildServiceProvider();
    #endregion
    return policed;
}

Recipe("25. Fluent, top to bottom: the whole configuration in one expression, then the context over it, then the words where they landed");
#region fluent-top-to-bottom
var configuration = new FathomConfiguration()
    .AddUser("ops", AuthProtocol.HmacSha1, "ops-auth-passphrase", PrivProtocol.Aes128, "ops-priv-passphrase");
configuration.Environments.Add("lab", lab => lab                                            // the tree: reach, cadence, and what is pulled
    .WithInterval(TimeSpan.FromSeconds(2)).WithStagger(TimeSpan.FromSeconds(1))          // the cadence, and how the first ticks spread
    .WithTimeout(TimeSpan.FromSeconds(1)).WithRetries(1)                                 // the wire: one attempt's timeout, one retransmit
    .WithDeadline(TimeSpan.FromSeconds(4)).WithInFlight(4).WithRate(50)                  // a whole exchange's bound, and the device's pace
    .WithBreaker(b => { b.FailureRatio = 0.5; b.MinimumThroughput = 4; b.BreakDuration = TimeSpan.FromSeconds(10); })
    .WithLogging(l => l.WithLevel(LogLevel.Warning))                                     // every kind under the environment, unless a level nearer says otherwise
    .Assign("loopback-community", "edge-pace", "odd-port")                               // the policies in force here, and only here
    .Variable("sysUpTime", v => v.WithObjects("ifInOctets.1").WithInterval(TimeSpan.FromSeconds(1)))   // what every target in lab pulls
    .Scope("dc-a", dc => dc
        .WithInterval(TimeSpan.FromSeconds(1))                                           // nearer wins: dc-a polls every second
        .Variable("system")                                                              // what every target beneath adds to the pull...
        .Variable("ifTable", v => v.WithInterval(TimeSpan.FromSeconds(3)))               // ...one branch at its own cadence
        .Target("core-1", "127.0.0.1:17161")
        .Target("core-2", "127.0.0.1:17162", t => t.WithCommunity("public").WithChannel(c => c.WithInFlight(1).WithRate(5))))
    .Scope("dc-b", dc => dc
        .WithRetries(0).WithTimeout(TimeSpan.FromMilliseconds(500))                      // a scope's own wire words
        .Target("edge-1", "127.0.0.1:17163", t => t.WithInterval(TimeSpan.FromSeconds(3)).WithTags("role=edge"))));
// The third layer: enforcement. A policy is a condition and an effect, in force wherever it is assigned
// (lab, above) and nowhere else, applied over whatever a row said, so one line corrects an estate.
configuration.Policies
    .Add("loopback-community", p => p.Where("In(\"127.0.0.0/8\")").Modify(s => s.WithCommunity("public")))                                        // by where the device is
    .Add("edge-pace", p => p.Where(t => t.Tag("role") == "edge").Modify(s => s.WithInFlight(2)))                                        // by what it is
    .Add("odd-port", p => p.Where("ResolvedEndPoint.Port == 17162").Modify(s => s.WithTimeout(TimeSpan.FromMilliseconds(750))));
configuration.Channels.Add("vault", c => c.WithAddress("127.0.0.1:17161").WithCommunity("public").WithChannel(ch => ch.WithDeadline(TimeSpan.FromSeconds(2))));   // minted on demand, never polled
configuration.Receivers.Add("traps", r => r.WithBind("127.0.0.1:0").WithBuffer(256));
configuration.Watches.Add("counters", w => w                                          // a subscription to what lab pulls: never polls
    .Rule("Object.Name == \"ifInOctets.1\" && Value.ToInt64() > 18161", LogLevel.Warning, "busy port"));

// A lambda condition lives in code, so this context is composed through the container rather than through a
// dictionary -- a file would carry the same policy as text.
await using FathomContext fluent = FathomContext.From(new Dictionary<string, object?>(), services => services.AddFathom(snmp => Copy(configuration, snmp)));
await fluent.StartAsync();                                                               // the tree, the plane, the receiver

foreach (SnmpTarget target in fluent.Environments.Targets.Select(node => node.Target))                               // the words, where they landed
    Print($"{target.Name,-7} timeout={target.Timeout.TotalSeconds}s retries={target.Retries} deadline={target.Deadline?.TotalSeconds}s inFlight={target.InFlight} rate={target.Rate} breaker={target.Breaker?.FailureRatio} community={target.Community}");
Print($"vault   -> {fluent.Channels.Create("vault").Target.Deadline?.TotalSeconds}s deadline, community {fluent.Channels.Create("vault").Target.Community}");

IFathomTargetNode coreOne = fluent.Environments.Targets["core-1"];                                  // the branches dc-a gave it, each with its own word
foreach (ISnmpVariableScope branch in coreOne.Variables)
    Print($"core-1 branch {branch.Branch,-8} every {(branch.PollOverrides?.Interval ?? fluent.Environments["lab"].Scopes["dc-a"].PollOverrides?.Interval)?.TotalSeconds}s");

await Task.Delay(TimeSpan.FromMilliseconds(2600));
Print($"status  {fluent.Status}");                                                       // the state of everything beneath, folded
await using ISnmpNotificationReceiver traps = fluent.Receivers.Create("traps");
await SnmpNotifications.Trap(linkDown, fluent.Senders.Create(new SnmpTarget { Name = "manager", EndPoint = traps.EndPoint })).SendAsync();
await foreach (SnmpNotification notification in traps.Take(1))
    Print($"trap    {notification.TrapOid} from {notification.Source}");
await fluent.StopAsync();
#endregion

Console.WriteLine();
Console.WriteLine("COOKBOOK-DONE");

// ── helpers ───────────────────────────────────────────────────────────────────────────────────────────

// The chain's graph, layered into the container's: the same verbs write the same graph, so copying is
// telling the container's options what the chain already said.
static void Copy(FathomConfiguration from, FathomConfiguration into)
{
    into.Security = from.Security;
    foreach ((string name, FathomEnvironmentOptions environment) in from.Environments) into.Environments[name] = environment;
    foreach ((string name, FathomPolicyOptions policy) in from.Policies) into.Policies[name] = policy;
    foreach ((string name, FathomWatchOptions watch) in from.Watches) into.Watches[name] = watch;
    foreach ((string name, SnmpChannelProfileOptions profile) in from.Channels) into.Channels[name] = profile;
    foreach ((string name, SnmpReceiverOptions receiver) in from.Receivers) into.Receivers[name] = receiver;
}

static ISnmpListener Serve(string name, int port, int interfaces)
{
    // Each OID named by its object in the typed modules (SNMPv2-MIB, IF-MIB) -- a scalar's Instance is its .0, a
    // column's Instance(i) its row i -- never a dotted string.
    var varbinds = new List<Varbind>
    {
        new(SnmpV2Mib.SysDescr.Instance.ToOid(), SnmpValue.OctetString($"cookbook switch {name}")),
        new(SnmpV2Mib.SysUpTime.Instance.ToOid(), SnmpValue.TimeTicks(123456)),
        new(SnmpV2Mib.SysName.Instance.ToOid(), SnmpValue.OctetString(name)),
        new(IfMib.IfNumber.Instance.ToOid(), SnmpValue.Integer(interfaces)),
    };
    for (int i = 1; i <= interfaces; i++)
    {
        varbinds.Add(new Varbind(IfMib.IfIndex.Instance((uint)i).ToOid(), SnmpValue.Integer(i)));
        varbinds.Add(new Varbind(IfMib.IfDescr.Instance((uint)i).ToOid(), SnmpValue.OctetString($"eth{i - 1}")));
        varbinds.Add(new Varbind(IfMib.IfOperStatus.Instance((uint)i).ToOid(), SnmpValue.Integer(i == interfaces ? 2 : 1)));
        varbinds.Add(new Varbind(IfMib.IfInOctets.Instance((uint)i).ToOid(), SnmpValue.Counter32((uint)(1000 * i + port))));
    }
    return SnmpVariableSet.From(varbinds, SnmpMib.Default).Serve(new IPEndPoint(IPAddress.Loopback, port), community: "public");
}

static void Recipe(string title)
{
    Console.WriteLine();
    Console.WriteLine($"== {title}");
}

static void Print(string text) => Console.WriteLine($"   {text}");

/// <summary>A row type binds itself: the MIB's shape becomes the C# type.</summary>
#region interface-record
internal sealed record Interface(int Index, string Description, uint InOctets, bool Up) : IMibRowBound<Interface>
{
    public static string Table => "ifTable";

    public static Interface Bind(SnmpRow row) => new(
        row.Get<int>("ifIndex"),
        row.Get<string>("ifDescr"),
        row.Get<uint>("ifInOctets"),
        row.Get<int>("ifOperStatus") is 1);
}
#endregion
