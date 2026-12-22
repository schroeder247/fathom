// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>What <c>AddSnmp</c> leaves does not depend on the order or the number of calls</b> (design review DI-08, DI-09).
/// The host's configuration is read whether it was registered before or after; code speaks after the file whichever
/// verb came first; and a thousand verbs leave one of each registration.
/// </summary>
public sealed class AddSnmpOrderTests
{
    private static IConfiguration File(params (string Key, string Value)[] words)
        => new ConfigurationBuilder().AddInMemoryCollection(words.ToDictionary(word => word.Key, word => (string?)word.Value)).Build();

    [Fact]
    public void The_hosts_configuration_is_read_when_it_is_registered_after_AddSnmp()
    {
        var services = new ServiceCollection();
        services.AddSnmp();
        services.AddSingleton(File(("Fathom:Targets:core-1:Address", "192.0.2.1")));
        using ServiceProvider provider = services.BuildServiceProvider();

        Assert.Contains("core-1", provider.GetRequiredService<IOptionsMonitor<FathomConfiguration>>().CurrentValue.Environments["default"].Targets.Keys);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Code_speaks_after_the_file_whichever_verb_came_first(bool verbFirst)
    {
        var services = new ServiceCollection();
        services.AddSingleton(File(("Fathom:Targets:core-1:Address", "192.0.2.1"), ("Fathom:Targets:core-1:Community", "from-the-file")));
        if (!verbFirst) services.AddSnmp();
        services.AddSnmpTarget("core-1", "192.0.2.1", target => target.Community = "from-code");
        using ServiceProvider provider = services.BuildServiceProvider();

        Assert.Equal("from-code", provider.GetRequiredService<IOptionsMonitor<FathomConfiguration>>().CurrentValue.Environments["default"].Targets["core-1"].Community);
    }

    [Fact]
    public void A_thousand_verbs_leave_one_of_each_registration()
    {
        var once = new ServiceCollection();
        once.AddSnmpTarget("core-0", "192.0.2.1");
        var services = new ServiceCollection();
        for (int device = 0; device < 1000; device++) services.AddSnmpTarget($"core-{device}", "192.0.2.1");

        // Each verb adds its own Configure and nothing else: what AddSnmp itself registers is said once.
        Assert.Equal(once.Count + 999, services.Count);
        Assert.Equal(
            once.Count(descriptor => descriptor.ServiceType == typeof(IValidateOptions<FathomConfiguration>)),
            services.Count(descriptor => descriptor.ServiceType == typeof(IValidateOptions<FathomConfiguration>)));
        using ServiceProvider provider = services.BuildServiceProvider();
        Assert.Equal(1000, provider.GetRequiredService<IOptionsMonitor<FathomConfiguration>>().CurrentValue.Environments["default"].Targets.Count);
    }

    /// <summary>A section named explicitly is the one read and the one injected by name, also after a verb.</summary>
    [Fact]
    public void A_section_bound_after_a_verb_is_the_one_injected_by_name()
    {
        IConfiguration section = File(("Targets:core-9:Address", "192.0.2.9"));
        var services = new ServiceCollection();
        services.AddSnmpTarget("core-1", "192.0.2.1");
        services.AddSnmp(section);
        using ServiceProvider provider = services.BuildServiceProvider();

        Assert.Same(section, provider.GetRequiredKeyedService<IConfiguration>(FathomConfiguration.Section));
        Assert.Equal(["core-1", "core-9"], provider.GetRequiredService<IOptionsMonitor<FathomConfiguration>>().CurrentValue.Environments["default"].Targets.Keys.Order());
    }
}
