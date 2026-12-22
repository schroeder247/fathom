// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>An agent and a receiver injected by name are the ones running now</b> (design review DI-03). The factories close
/// and open the real listener as the configuration changes; the container used to keep the first one, so after a reload
/// <c>[FromKeyedServices("sim")] ISnmpListener</c> was a closed socket, and a receiver's changed words were never taken.
/// </summary>
public sealed class NamedEndpointsFollowTests
{
    private static readonly Oid LinkDown = Oid.Parse("1.3.6.1.6.3.1.1.5.3");

    private sealed class Written : ConfigurationProvider, IConfigurationSource
    {
        public IConfigurationProvider Build(IConfigurationBuilder builder) => this;

        public void Write(params (string Key, string Value)[] words)
        {
            Data = words.ToDictionary(word => word.Key, word => (string?)word.Value, StringComparer.OrdinalIgnoreCase);
            OnReload();
        }
    }

    private static async Task<(ServiceProvider Provider, Written File, FakeLogCollector Log)> StartAsync(params (string Key, string Value)[] words)
    {
        var file = new Written();
        file.Write(words);
        var services = new ServiceCollection();
        services.AddLogging(logging => logging.AddFakeLogging());
        services.AddSnmp(new ConfigurationBuilder().Add(file).Build().GetSection("Fathom"));
        ServiceProvider provider = services.BuildServiceProvider();
        foreach (IHostedService hosted in provider.GetServices<IHostedService>()) await hosted.StartAsync(TestContext.Current.CancellationToken);
        return (provider, file, provider.GetRequiredService<FakeLogCollector>());
    }

    private static async Task TrapAsync(IPEndPoint to)
    {
        await using var engine = new SnmpEngine();
        var sender = new SnmpNotificationSender(engine.Exchange, new BerSnmpCodec(), RandomRequestIds.Shared, new SnmpTarget { Name = "nms", EndPoint = to });
        await SnmpNotifications.Trap(LinkDown, sender).SendAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task An_injected_receiver_reads_on_across_a_change_of_its_words()
    {
        (ServiceProvider provider, Written file, _) = await StartAsync(("Fathom:Receivers:traps:Bind", "127.0.0.1:0"));
        await using (provider)
        {
            ISnmpNotificationReceiver traps = provider.GetRequiredKeyedService<ISnmpNotificationReceiver>("traps");
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            stop.CancelAfter(TimeSpan.FromSeconds(30));
            await using IAsyncEnumerator<SnmpNotification> reading = traps.GetAsyncEnumerator(stop.Token);   // one reader, begun before the change

            IPEndPoint first = traps.EndPoint;
            await TrapAsync(first);
            Assert.True(await reading.MoveNextAsync());

            file.Write(("Fathom:Receivers:traps:Bind", "127.0.0.1:0"), ("Fathom:Receivers:traps:Buffer", "16"));   // the same name, another receiver

            IPEndPoint second = traps.EndPoint;
            Assert.NotEqual(first.Port, second.Port);
            Assert.Same(traps, provider.GetRequiredKeyedService<ISnmpNotificationReceiver>("traps"));
            await TrapAsync(second);
            Assert.True(await reading.MoveNextAsync());                                             // the same await foreach, the new socket
            Assert.Equal(LinkDown, reading.Current.TrapOid);

            file.Write();                                                                           // the name is taken out: the stream ends
            Assert.False(await reading.MoveNextAsync());
        }
    }

    [Fact]
    public async Task An_injected_listener_is_the_agent_bound_now()
    {
        string serves = Path.Combine(Directory.CreateTempSubdirectory("fathom-sim-").FullName, "sim.json");
        await File.WriteAllTextAsync(serves, SnmpVariableSet.From([new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("sim"))], SnmpMib.Default).ToJson(), TestContext.Current.CancellationToken);
        (ServiceProvider provider, Written file, _) = await StartAsync(("Fathom:Agents:sim:Bind", "127.0.0.1:0"), ("Fathom:Agents:sim:Serves", serves), ("Fathom:Agents:sim:Community", "public"));
        await using (provider)
        {
            ISnmpListener sim = provider.GetRequiredKeyedService<ISnmpListener>("sim");
            int first = sim.EndPoint.Port;
            sim.Dispose();                                                                          // the container's: ends nothing
            Assert.Equal(first, sim.EndPoint.Port);

            file.Write(("Fathom:Agents:sim:Bind", "127.0.0.1:0"), ("Fathom:Agents:sim:Serves", serves), ("Fathom:Agents:sim:Community", "lab"));

            Assert.NotEqual(first, sim.EndPoint.Port);                                              // bound again on its new words, and the view says so
            await using var engine = new SnmpEngine();
            await using ISnmpChannel asked = engine.CreateChannel(new SnmpTarget { Name = "sim", EndPoint = sim.EndPoint, Community = "lab" });
            Assert.NotEmpty(await asked.GetNextAsync([Oid.Parse("1.3")], TestContext.Current.CancellationToken).ToListAsync(TestContext.Current.CancellationToken));
        }
    }

    /// <summary><b>1509.</b> A receiver that cannot be opened is said by name, and the others carry on.</summary>
    [Fact]
    public async Task A_receiver_a_change_cannot_open_is_said_and_the_rest_still_receive()
    {
        (ServiceProvider provider, Written file, FakeLogCollector log) = await StartAsync(("Fathom:Receivers:traps:Bind", "127.0.0.1:0"));
        await using (provider)
        {
            ISnmpNotificationReceiver traps = provider.GetRequiredKeyedService<ISnmpNotificationReceiver>("traps");
            int taken = traps.EndPoint.Port;

            file.Write(("Fathom:Receivers:traps:Bind", "127.0.0.1:0"), ("Fathom:Receivers:lost:Bind", $"127.0.0.1:{taken}"));

            Assert.Contains(log.GetSnapshot(), record => record.Id.Id == 1509 && record.Message.Contains("'lost'", StringComparison.Ordinal));
            Assert.Equal(taken, traps.EndPoint.Port);
        }
    }
}
