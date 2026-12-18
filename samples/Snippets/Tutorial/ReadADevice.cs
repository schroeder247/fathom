// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom;
using Fathom.Mibs;

namespace Snippets.Tutorial;

// docfx/articles/tutorial/01-read-a-device.md: the first read, through the context: a configuration names the device,
// the context realises it, and the device is read by name.
internal static class ReadADevice
{
    [ConfigurationExample("tutorial-read-a-device-configuration")]
    public static FathomConfiguration Configuration()
    {
        #region tutorial-read-a-device-configuration
        FathomConfiguration configuration = new FathomConfiguration()
            .Environment("lab", lab => lab.WithCommunity("public")
                .Target("core-1", "127.0.0.1:17161"));
        #endregion
        return configuration;
    }

    public static async Task ReadAsync(FathomConfiguration configuration, Func<IFathomTargetNode, Task> steps)
    {
        #region tutorial-read-a-device-read
        await using FathomContext context = FathomContext.From(configuration);
        IFathomTargetNode core = context.Environments.Targets["core-1"];

        SnmpVariableSet system = await core.ReadAsync(["sysName", "sysDescr", "sysUpTime"]);
        Console.WriteLine($"{system.Get<string>("sysName")}: {system.Get<string>("sysDescr")}, up {system.Get<TimeSpan>("sysUpTime")}");
        #endregion
        await steps(core);
    }

    public static async Task TypedAsync(IFathomTargetNode core)
    {
        #region tutorial-read-a-device-typed
        string name = await core.GetValueAsync(SnmpV2Mib.SysName);
        int interfaces = await core.GetValueAsync(IfMib.IfNumber);
        Console.WriteLine($"{name} has {interfaces} interfaces");
        #endregion
    }
}
