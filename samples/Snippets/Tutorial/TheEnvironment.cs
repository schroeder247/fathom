// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Snippets.Tutorial;

// docfx/articles/tutorial/04-the-environment.md: three devices as one tree, read with one verb at any depth.
internal static class TheEnvironment
{
    [ConfigurationExample("tutorial-the-environment-configuration")]
    public static FathomConfiguration Configuration()
    {
        #region tutorial-the-environment-configuration
        FathomConfiguration configuration = new FathomConfiguration().Environment("lab", lab => lab
            .WithInterval(TimeSpan.FromSeconds(10)).WithTimeout(TimeSpan.FromSeconds(2)).WithRetries(1).WithStagger(TimeSpan.FromSeconds(4))
            .Scope("dc-a", scope => scope.WithInterval(TimeSpan.FromSeconds(5)).WithStagger(TimeSpan.FromSeconds(2))
                .Variable("system")
                .Variable("ifTable", v => v.WithInterval(TimeSpan.FromSeconds(2)))
                .Target("core-1", "127.0.0.1:17161", t => t.WithCommunity("public"))
                .Target("core-2", "127.0.0.1:17162", t => t.WithCommunity("public").WithChannel(c => c.Timeout = TimeSpan.FromSeconds(1))))
            .Scope("dc-b", scope => scope
                .Target("edge-1", "127.0.0.1:17163", t => t.WithCommunity("public").Variable("system"))));
        #endregion
        return configuration;
    }

    public static async Task ContextAsync(FathomConfiguration configuration, Func<FathomEnvironment, Task> steps)
    {
        #region tutorial-the-environment-context
        await using FathomContext context = FathomContext.From(configuration);
        FathomEnvironment environment = context.Environments["lab"];
        #endregion
        await steps(environment);
    }

    public static IFathomTargetNode Tree(FathomEnvironment environment)
    {
        #region tutorial-the-environment-tree
        foreach (IFathomScope scope in environment.Scopes)
            Console.WriteLine($"{scope.Name}: {string.Join(", ", scope.Targets.Select(t => t.Name))}");

        IFathomTargetNode core = environment.Scopes["dc-a"]["core-1"];
        Console.WriteLine($"{core.Target.Name} at {core.Target.EndPoint}, branches: {string.Join(", ", core.Variables.Select(b => b.Branch.Name))}");
        #endregion
        return core;
    }

    public static async Task OneVerbAsync(FathomEnvironment environment)
    {
        #region tutorial-the-environment-one-verb
        await foreach (SnmpVariableSample sample in environment.GetAsync(["sysName"]))
            Console.WriteLine($"{sample.Scope}/{sample.Target}: {sample.Value}");
        #endregion
    }

    public static async Task WhereAsync(FathomEnvironment environment)
    {
        #region tutorial-the-environment-where
        IFathomScope cores = environment.Where(target => target.Name.StartsWith("core", StringComparison.Ordinal));
        await foreach (SnmpVariableSample sample in cores.GetAsync(["sysDescr"]))
            Console.WriteLine($"{sample.Target}: {sample.Value}");

        SnmpVariableSetCollection systems = await environment.SnapshotAsync("system");
        Console.WriteLine($"{systems.Count} sets; core-2 sysName.0 = {systems["core-2"].Get<string>("sysName")}");
        #endregion
    }

    // The region builds a container; the pair is the configuration that container holds. Run off the caller's
    // synchronization context, since the region awaits.
    [ConfigurationExample("tutorial-the-environment-container")]
    public static FathomConfiguration Container() => Task.Run(ContainerAsync).GetAwaiter().GetResult();

    private static async Task<FathomConfiguration> ContainerAsync()
    {
        #region tutorial-the-environment-container
        await using ServiceProvider provider = new ServiceCollection()
            .AddFathom(snmp => snmp.Environments.Add("lab", lab => lab.Scope("dc-a", scope => scope
                .WithInterval(TimeSpan.FromSeconds(5))
                .Variable("system")
                .Target("core-1", "127.0.0.1:17161", t => t.WithCommunity("public")))))
            .BuildServiceProvider();
        FathomEnvironment environment = provider.GetRequiredService<FathomEnvironments>()["lab"];
        #endregion
        return provider.GetRequiredService<IOptions<FathomConfiguration>>().Value;
    }
}
