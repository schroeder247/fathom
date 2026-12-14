// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom;
using Fathom.Snmp;

namespace Snippets.HowTo;

// docfx/articles/how-to/compose-a-request.md: the read verbs at every depth, and the Setup block every how-to links to.
internal static class ComposeARequest
{
    [ConfigurationExample("compose-a-request-configuration")]
    public static FathomConfiguration Configuration()
    {
        #region compose-a-request-configuration
        FathomConfiguration configuration = new FathomConfiguration()
            .Environment("lab", lab => lab.Target("core-1", "10.0.0.1", target => target.WithCommunity("public")));
        #endregion
        return configuration;
    }

    public static async Task SetupAsync(FathomConfiguration configuration)
    {
        #region compose-a-request-setup
        await using FathomContext context = FathomContext.From(configuration);

        ISnmpChannelFactory factory = context.Channels;        // mints channels over the context's one socket set
        SnmpMib mib = context.Mib;                             // the names the context resolves against
        SnmpTarget target = context.Environments.Targets["core-1"].Target;
        await using ISnmpChannel channel = factory.Create(target);
        #endregion
    }

    public static async Task<SnmpVariableSet> ReadSeveralAsync(ISnmpChannel channel)
    {
        #region compose-a-request-read-several
        SnmpVariableSet read = await channel.ReadAsync(["sysName", "sysUpTime", "sysContact"]);

        Console.WriteLine($"{read.Get<string>("sysName")} up {read.Get<TimeSpan>("sysUpTime")}");
        #endregion
        return read;
    }

    public static async Task StreamAsync(ISnmpChannel channel, SnmpMib mib)
    {
        #region compose-a-request-stream
        await foreach (SnmpVariableSample sample in channel.GetAsync([mib.Reference("sysName"), mib.Reference("ifNumber")]))
            Console.WriteLine($"{sample.Object.Name} = {sample.Value} at {sample.At:HH:mm:ss}");
        #endregion
    }

    public static async Task SnapshotAsync(ISnmpChannel channel)
    {
        #region compose-a-request-snapshot
        SnmpVariableSet system = await channel.SnapshotAsync("system");
        SnmpVariableSet later = await channel.SnapshotAsync("system");

        foreach (SnmpVariableDelta change in system.Diff(later).Changed)
            Console.WriteLine(change);                          // sysUpTimeInstance: 00:20:34.57 → 00:20:34.58
        #endregion
    }

    public static async Task AnyDepthAsync(FathomContext context)
    {
        #region compose-a-request-any-depth
        FathomEnvironments environment = context.Environments;

        await foreach (SnmpVariableSample sample in environment.GetAsync(["sysName"]))
            Console.WriteLine($"{sample.Environment}/{sample.Target}: {sample.Value}");

        SnmpVariableSetCollection systems = await environment.SnapshotAsync("system");   // one set per target, by name
        Console.WriteLine(systems["core-1"].Get<string>("sysDescr"));
        #endregion
    }
}
