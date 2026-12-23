// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom;
using Fathom.Snmp;

namespace Snippets.HowTo;

// docfx/articles/how-to/compose-a-request.md: the read verbs at every depth, and the Setup block every how-to links to.
internal static class ComposeARequest
{
    [ConfigurationExample("compose-a-request-configuration")]
    public static FathomConfig Configuration()
    {
        #region compose-a-request-configuration
        FathomConfig config = new FathomConfig()
            .Environment("lab", lab => lab.Target("core-1", "10.0.0.1", target => target.WithCommunity("public")));
        #endregion
        return config;
    }

    public static async Task SetupAsync(FathomConfig config)
    {
        #region compose-a-request-setup
        await using FathomHost fathom = FathomHost.From(config);

        IFathomTargetNode core = fathom.Environments.Targets["core-1"];   // the device, by its name
        SnmpMib mib = fathom.Mib;                                         // the names the host resolves against
        #endregion

        #region compose-a-request-setup-channel
        ISnmpChannelFactory factory = fathom.Channels;        // mints channels over the host's one socket set
        SnmpTarget target = core.Target;
        await using ISnmpChannel channel = factory.Create(target);
        #endregion
    }

    public static async Task<SnmpVariableSet> ReadSeveralAsync(IFathomTargetNode core)
    {
        #region compose-a-request-read-several
        SnmpVariableSet read = await core.GetVariablesAsync(["sysName", "sysUpTime", "sysContact"]);

        Console.WriteLine($"{read.Get<string>("sysName")} up {read.Get<TimeSpan>("sysUpTime")}");
        #endregion
        return read;
    }

    public static async Task StreamAsync(IFathomTargetNode core, SnmpMib mib)
    {
        #region compose-a-request-stream
        await foreach (SnmpVariableSample sample in core.GetAsync([mib.Reference("sysName"), mib.Reference("ifNumber")]))
            Console.WriteLine($"{sample.Object.Name} = {sample.Value} at {sample.At:HH:mm:ss}");
        #endregion
    }

    public static async Task SnapshotAsync(IFathomTargetNode core)
    {
        #region compose-a-request-snapshot
        SnmpVariableSet system = await core.GetSubtreeAsync("system");
        SnmpVariableSet later = await core.GetSubtreeAsync("system");

        foreach (SnmpVariableDelta change in system.Diff(later).Changed)
            Console.WriteLine(change);                          // sysUpTimeInstance: 00:20:34.57 → 00:20:34.58
        #endregion
    }

    public static async Task AnyDepthAsync(FathomHost fathom)
    {
        #region compose-a-request-any-depth
        FathomEnvironments environment = fathom.Environments;

        await foreach (SnmpVariableSample sample in environment.GetAsync(["sysName"]))
            Console.WriteLine($"{sample.Environment}/{sample.Target}: {sample.Value}");

        SnmpVariableSetCollection systems = await environment.GetSubtreeAsync("system");   // one set per target, by name
        Console.WriteLine(systems["core-1"].Get<string>("sysDescr"));
        #endregion
    }
}
