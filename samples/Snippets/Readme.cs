// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom;
using Microsoft.Extensions.Configuration;

namespace Snippets;

// README.md: the quickstart's C# -- the lab's configuration read from its file, and the same configuration in code.
internal static class Readme
{
    public static async Task FromTheFileAsync()
    {
        #region readme-from-the-file
        IConfiguration file = new ConfigurationBuilder().AddYamlFile(Path.GetFullPath("samples/Lab/lab.yaml")).Build();
        await using FathomContext context = FathomContext.From(file);

        SnmpVariableSet system = await context.Environments.Targets["core-1"].ReadAsync(["sysName", "sysUpTime"]);
        Console.WriteLine($"{system.Get<string>("sysName")} up {system.Get<TimeSpan>("sysUpTime")}");
        #endregion
    }

    [ConfigurationExample("readme-code-first")]
    public static FathomConfiguration CodeFirst()
    {
        #region readme-code-first
        FathomConfiguration configuration = new FathomConfiguration()
            .Environment("lab", lab => lab.WithCommunity("public").WithTimeout(TimeSpan.FromSeconds(2)).WithRetries(1)
                .Scope("dc-a", site => site
                    .Target("core-1", "127.0.0.1:1161")
                    .Target("core-2", "127.0.0.1:1162")));
        #endregion
        return configuration;
    }
}
