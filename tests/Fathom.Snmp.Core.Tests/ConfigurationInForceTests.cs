// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>The configuration in force is the last one that validated</b> (design review DI-01). A reload with a typo used to
/// leave the options monitor with nothing, so every injected channel and client threw from every call until the file
/// was fixed. Now the change is refused and said (1027), what was injected keeps working on the configuration it had,
/// and the change that validates again is taken (1028). This is <c>services.AddSnmp(section)</c>, the door with no
/// layer of its own beneath it.
/// </summary>
public sealed class ConfigurationInForceTests
{
    // A file that is rewritten whole: the in-memory provider cannot take a key away again.
    private sealed class Written : ConfigurationProvider, IConfigurationSource
    {
        public IConfigurationProvider Build(IConfigurationBuilder builder) => this;

        public void Write(params (string Key, string Value)[] words)
        {
            Data = words.ToDictionary(word => word.Key, word => (string?)word.Value, StringComparer.OrdinalIgnoreCase);
            OnReload();
        }
    }

    private static (ServiceProvider Provider, Written File, FakeLogCollector Log) Host(string address)
    {
        var file = new Written();
        file.Write(("Fathom:Targets:core-1:Address", address));
        IConfigurationRoot root = new ConfigurationBuilder().Add(file).Build();
        var services = new ServiceCollection();
        services.AddLogging(logging => logging.AddFakeLogging());
        services.AddSnmp(root.GetSection("Fathom"));
        ServiceProvider provider = services.BuildServiceProvider();
        return (provider, file, provider.GetRequiredService<FakeLogCollector>());
    }

    [Fact]
    public async Task A_change_that_does_not_validate_leaves_what_was_injected_working_and_is_said()
    {
        await using ISnmpListener device = SnmpVariableSet.From([new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1"))], SnmpMib.Default).Serve();
        string address = device.EndPoint.ToString();
        (ServiceProvider provider, Written file, FakeLogCollector log) = Host(address);
        await using (provider)
        {
            ISnmpChannel channel = provider.GetRequiredKeyedService<ISnmpChannel>("core-1");
            IOptionsMonitor<FathomConfiguration> options = provider.GetRequiredService<IOptionsMonitor<FathomConfiguration>>();
            FathomConfiguration good = options.CurrentValue;
            int heard = 0;
            using IDisposable? listening = options.OnChange(_ => heard++);

            file.Write(("Fathom:Targets:core-1:Address", address), ("Fathom:Targetz:core-2:Address", "192.0.2.9"));   // a typo: a key the graph does not have

            FathomConfiguration inForce = options.CurrentValue;                                    // read, not thrown: the last one that validated
            Assert.Equal(good.Environments["default"].Targets.Keys, inForce.Environments["default"].Targets.Keys);
            Assert.Equal("core-1", (await channel.GetVariablesAsync(["sysName.0"])).Get<string>("sysName.0"));
            Assert.Equal("core-1", provider.GetRequiredKeyedService<ISnmpChannel>("core-1").Target.Name);
            FakeLogRecord refused = Assert.Single(log.GetSnapshot(), record => record.Id.Id == 1027);
            Assert.Contains("Targetz", refused.Message, StringComparison.Ordinal);
            Assert.True(heard >= 1);                                                               // a follower is told, and reads the configuration in force

            file.Write(("Fathom:Targets:core-1:Address", address), ("Fathom:Targets:core-2:Address", address));

            Assert.Equal(["core-1", "core-2"], options.CurrentValue.Environments["default"].Targets.Keys.Order());
            Assert.Single(log.GetSnapshot(), record => record.Id.Id == 1028);
            Assert.Equal("core-1", (await provider.GetRequiredKeyedService<ISnmpChannel>("core-2").GetVariablesAsync(["sysName.0"])).Get<string>("sysName.0"));
        }
    }

    /// <summary>The first configuration has nothing behind it: a host that starts on one that does not validate is told so, at once.</summary>
    [Fact]
    public void The_first_configuration_has_no_last_good_and_is_refused_outright()
    {
        IConfigurationRoot root = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Fathom:Targetz:core-1:Address"] = "192.0.2.1" })
            .Build();
        var services = new ServiceCollection();
        services.AddSnmp(root.GetSection("Fathom"));
        using ServiceProvider provider = services.BuildServiceProvider();

        Exception refused = Assert.ThrowsAny<Exception>(() => provider.GetRequiredService<IOptionsMonitor<FathomConfiguration>>().CurrentValue);
        Assert.Contains("Targetz", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>The health check says the difference: a host running on its last good configuration works, and wants its file fixed.</summary>
    [Fact]
    public async Task The_health_check_is_degraded_while_a_change_is_refused()
    {
        var file = new Written();
        file.Write(("Fathom:Targets:core-1:Address", "127.0.0.1:16190"));
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddFathom(new ConfigurationBuilder().Add(file).Build().GetSection("Fathom"));
        await using ServiceProvider provider = services.BuildServiceProvider();
        HealthCheckService health = provider.GetRequiredService<HealthCheckService>();
        Assert.Equal(HealthStatus.Healthy, (await health.CheckHealthAsync()).Entries[FathomHealthCheck.Name].Status);

        file.Write(("Fathom:Targets:core-1:Address", "127.0.0.1:16190"), ("Fathom:Targetz:core-2:Address", "192.0.2.9"));

        HealthReportEntry refused = (await health.CheckHealthAsync()).Entries[FathomHealthCheck.Name];
        Assert.Equal(HealthStatus.Degraded, refused.Status);
        Assert.Contains("Targetz", refused.Exception!.Message, StringComparison.Ordinal);

        file.Write(("Fathom:Targets:core-1:Address", "127.0.0.1:16190"));
        Assert.Equal(HealthStatus.Healthy, (await health.CheckHealthAsync()).Entries[FathomHealthCheck.Name].Status);
    }
}
