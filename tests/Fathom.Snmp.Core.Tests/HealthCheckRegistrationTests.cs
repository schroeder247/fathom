// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>The check is registered once, in the host's words when it has any.</b> <c>AddFathom</c> registered it under a
/// fixed name with no tags, so a host whose readiness endpoint selects checks by tag could not include it, and a second
/// registration of its own failed on the duplicate name. <c>AddHealthChecks().AddFathom(...)</c> replaces the default,
/// whichever of the two is called first.
/// </summary>
public sealed class HealthCheckRegistrationTests
{
    private static IServiceCollection Fathom(IServiceCollection services)
        => services.AddFathom(configuration => configuration.Environment("lab", lab => lab.Target("core-1", "127.0.0.1:16102")));

    private static HealthCheckRegistration[] Registered(IServiceCollection services)
    {
        using ServiceProvider provider = services.BuildServiceProvider();
        return [.. provider.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations];
    }

    [Fact]
    public void Without_words_of_its_own_the_host_has_the_default_check()
    {
        HealthCheckRegistration check = Assert.Single(Registered(Fathom(new ServiceCollection())));

        Assert.Equal(FathomHealthCheck.Name, check.Name);
        Assert.Empty(check.Tags);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_hosts_registration_replaces_the_default_whichever_comes_first(bool fathomFirst)
    {
        var services = new ServiceCollection();
        if (fathomFirst) Fathom(services);
        services.AddHealthChecks().AddFathom(name: "snmp", failureStatus: HealthStatus.Degraded, tags: ["ready"], timeout: TimeSpan.FromSeconds(3));
        if (!fathomFirst) Fathom(services);

        HealthCheckRegistration check = Assert.Single(Registered(services));

        Assert.Equal("snmp", check.Name);
        Assert.Equal(HealthStatus.Degraded, check.FailureStatus);
        Assert.Equal(["ready"], check.Tags);
        Assert.Equal(TimeSpan.FromSeconds(3), check.Timeout);
    }
}
