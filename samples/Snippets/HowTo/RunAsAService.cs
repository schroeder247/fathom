// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace Fathom.Samples.Snippets.HowTo;

// docfx/articles/how-to/run-as-a-service.md: the worker-service shape with AddSnmp() in it.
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
            .AddSnmp();                       // the host's Fathom section, followed as the host reloads it

        using IHost host = builder.Build();
        await host.RunAsync();
        #endregion
    }
}
