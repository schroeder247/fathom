// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
#region index-host-usings
using Fathom;
using Fathom.Mibs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
#endregion

namespace Snippets;

// docfx/index.md: the other way in. Program.cs is the landing page's console program; this is the same device in an
// application that has a host, where the configuration is the host's and a device is injected by its name.
internal static class Landing
{
    public static IHost InAnApplication(string[] args)
    {
        #region index-in-an-application
        HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);
        builder.AddFathom();                                  // the Fathom section of the host's configuration
        builder.Services.AddSingleton<Inventory>();

        IHost host = builder.Build();
        #endregion
        return host;
    }

    #region index-inject-a-device
    public sealed class Inventory([FromKeyedServices("core-1")] IFathomTargetNode core)
    {
        public async Task<string> NameAsync() => await core.GetAsync(SnmpV2Mib.SysName);
    }
    #endregion
}
