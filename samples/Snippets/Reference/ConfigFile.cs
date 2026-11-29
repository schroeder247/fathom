// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace Fathom.Samples.Snippets.Reference;

// docfx/articles/reference/config-file.md: the configuration's every key; one graph, two faces.
internal static class ConfigFile
{
    public static void TwoFaces(string[] args, IConfiguration configuration)
    {
        #region config-file-two-faces
        // The host's own configuration is the configuration, under its Fathom section, followed as the host reloads it.
        HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);
        builder.Services.AddSnmp();

        // Or a section given explicitly; or a configuration in code; or a hashtable from a shell.
        using FathomContext context = FathomContext.From(configuration.GetSection("Fathom"));
        #endregion
    }
}
