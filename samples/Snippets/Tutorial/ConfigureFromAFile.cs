// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Cli;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Fathom.Samples.Snippets.Tutorial;

// docfx/articles/tutorial/08-configure-from-a-file.md: the configuration of step 4, the same words in a file.
internal static class ConfigureFromAFile
{
    public static async Task<int> BindItAsync()
    {
        #region tutorial-configure-from-a-file-bind-it
        IConfiguration configuration = new ConfigurationBuilder().SetBasePath(AppContext.BaseDirectory).AddYamlFile("fathom.yaml").Build();

        using FathomContext context = FathomContext.From(configuration.GetSection("Fathom"));   // a context over the section
        // or, in a container:
        await using ServiceProvider provider = new ServiceCollection().AddSnmp(configuration.GetSection("Fathom")).BuildServiceProvider();
        SnmpEnvironment environment = provider.GetRequiredService<SnmpEnvironments>()["lab"];
        #endregion
        return environment.Targets.Count;
    }
}
