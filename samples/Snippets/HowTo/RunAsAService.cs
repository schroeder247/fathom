// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Snippets.HowTo;

// docfx/articles/how-to/run-as-a-service.md: the worker-service shape with AddFathom() in it.
internal static class RunAsAService
{
    public static async Task HostAsync(string[] args)
    {
        #region run-as-a-service-host
        HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);
        if (Environment.GetEnvironmentVariable("CREDENTIALS_DIRECTORY") is { Length: > 0 } credentials)
            builder.Configuration.AddKeyPerFile(credentials, optional: true);   // systemd's LoadCredential, a Kubernetes secret mount

        builder.Services
            .AddSystemd()                     // sd_notify READY and STOPPING, the watchdog, journald levels -- only under systemd
            .AddWindowsService()              // the service control manager -- only as a Windows service
            .AddFathom();                       // the host's Fathom section, followed as the host reloads it

        using IHost host = builder.Build();
        await host.RunAsync();
        #endregion
    }

    [ConfigurationExample("run-as-a-service-configuration")]
    public static FathomConfiguration Configuration()
    {
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        #region run-as-a-service-configuration
        builder.Services.AddFathom(fathom => fathom
            .WithLogging(logging => logging.WithBuffer(LogLevel.Debug))
            .Environment("site", site => site
                .WithInterval(TimeSpan.FromSeconds(2))
                .Scope("lab", lab => lab.Target("sim-1", "127.0.0.1:18171", sim => sim.WithCommunity("public"))))
            .Watch("counters", counters => counters.WithObjects("sysName", "sysUpTime")));
        #endregion
        using ServiceProvider provider = builder.Services.BuildServiceProvider();
        return provider.GetRequiredService<IOptions<FathomConfiguration>>().Value;
    }
}
