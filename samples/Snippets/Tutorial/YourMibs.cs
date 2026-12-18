// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom;
using Fathom.Snmp;
using Snippets.Reference;

namespace Snippets.Tutorial;

// docfx/articles/tutorial/03-your-mibs.md: the corpus, a vendor's MIB configured beside the targets, read by name,
// then compiled into types. AcmeFanMib is declared in Reference/MibsAsTypes.cs over samples/Snippets/Mibs/ACME-FAN-MIB.mib.
internal static class YourMibs
{
    public static SnmpMib Corpus()
    {
        #region tutorial-your-mibs-corpus
        SnmpMib mib = SnmpMib.Default;
        SnmpObjectReference sysName = mib.Reference("sysName.0");
        Console.WriteLine(sysName.Oid);
        Console.WriteLine(mib.Describe(Oid.Parse("1.3.6.1.2.1.2.2.1.10.3")));
        #endregion
        return mib;
    }

    [ConfigurationExample("tutorial-your-mibs-configuration")]
    public static FathomConfiguration Configuration()
    {
        #region tutorial-your-mibs-configuration
        FathomConfiguration configuration = new FathomConfiguration()
            .WithMibs(mibs => mibs.Modules.Add("Mibs/ACME-FAN-MIB.mib"))
            .Environment("lab", lab => lab.WithCommunity("public").Target("core-1", "127.0.0.1:17161"));
        #endregion
        return configuration;
    }

    public static async Task ReadByNameAsync(FathomConfiguration configuration)
    {
        #region tutorial-your-mibs-read-by-name
        await using FathomContext context = FathomContext.From(configuration);
        IFathomTargetNode core = context.Environments.Targets["core-1"];

        Console.WriteLine(context.Mib.Reference("acmeFanSpeed").Oid);
        await foreach (SnmpVariableSample fan in core.WalkAsync("acmeFanSpeed"))
            Console.WriteLine($"{fan.Object.Name} = {fan.Value}");
        #endregion
    }

    public static async Task TypedAsync(IFathomTargetNode core)
    {
        #region tutorial-your-mibs-typed
        IReadOnlyDictionary<(int, int), AcmeFanMib.AcmeFanEntry> fans = await core.TableAsync(AcmeFanMib.AcmeFanTable);   // keyed by (tray, slot)
        foreach (((int tray, int slot), AcmeFanMib.AcmeFanEntry fan) in fans)
            Console.WriteLine($"tray {tray}, slot {slot}: {fan.AcmeFanSpeed} rpm");
        #endregion
    }

    public static async Task CompileAtRunTimeAsync(FathomConfiguration configuration)
    {
        #region tutorial-your-mibs-compile-at-run-time
        await using FathomContext context = FathomContext.From(configuration, services => services.AddSnmpMibCompiler());
        #endregion
    }
}
