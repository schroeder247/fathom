// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.DependencyInjection;

namespace Fathom.Samples.Snippets.Tutorial;

// docfx/articles/tutorial/04-the-environment.md: three devices as one tree, read with one verb at any depth.
internal static class TheEnvironment
{
    public static async Task ConfigurationAsync(Func<SnmpEnvironment, Task> steps)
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

        using FathomContext context = FathomContext.From(configuration);
        SnmpEnvironment environment = context.Environments["lab"];
        #endregion
        await steps(environment);
    }

    public static ISnmpTargetNode Tree(SnmpEnvironment environment)
    {
        #region tutorial-the-environment-tree
        foreach (ISnmpScope scope in environment.Scopes)
            Console.WriteLine($"{scope.Name}: {string.Join(", ", scope.Targets.Select(t => t.Name))}");

        ISnmpTargetNode core = environment.Scopes["dc-a"]["core-1"];
        Console.WriteLine($"{core.Target.Name} at {core.Target.EndPoint}, branches: {string.Join(", ", core.Variables.Select(b => b.Branch.Name))}");
        #endregion
        return core;
    }

    public static async Task OneVerbAsync(SnmpEnvironment environment)
    {
        #region tutorial-the-environment-one-verb
        await foreach (SnmpVariableSample sample in environment.GetAsync(["sysName.0"]))
            Console.WriteLine($"{sample.Scope}/{sample.Target}: {sample.Value}");
        #endregion
    }

    public static async Task WhereAsync(SnmpEnvironment environment)
    {
        #region tutorial-the-environment-where
        ISnmpScope cores = environment.Where(target => target.Name.StartsWith("core", StringComparison.Ordinal));
        await foreach (SnmpVariableSample sample in cores.GetAsync(["sysDescr.0"]))
            Console.WriteLine($"{sample.Target}: {sample.Value}");

        SnmpVariableSetCollection systems = await environment.SnapshotAsync("system");
        Console.WriteLine($"{systems.Count} sets; core-2 sysName.0 = {systems["core-2"].Get<string>("sysName.0")}");
        #endregion
    }

    public static async Task ContainerAsync()
    {
        #region tutorial-the-environment-container
        await using ServiceProvider provider = new ServiceCollection()
            .AddSnmp(snmp => snmp.Environments.Add("lab", lab => lab.Scope("dc-a", scope => scope
                .WithInterval(TimeSpan.FromSeconds(5))
                .Variable("system")
                .Target("core-1", "127.0.0.1:17161", t => t.WithCommunity("public")))))
            .BuildServiceProvider();
        SnmpEnvironment environment = provider.GetRequiredService<SnmpEnvironments>()["lab"];
        #endregion
    }
}
