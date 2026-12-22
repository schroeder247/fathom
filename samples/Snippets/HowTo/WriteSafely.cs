// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom;
using Fathom.Mibs;
using Fathom.Snmp;
using Microsoft.Extensions.DependencyInjection;

namespace Snippets.HowTo;

// docfx/articles/how-to/write-safely.md: a SET is a read of the result; the safety is composition.
internal static class WriteSafely
{
    public static async Task<Varbind> OneObjectAsync(ISnmpChannel channel)
    {
        #region write-safely-one-object
        string now = await channel.SetAsync(SnmpV2Mib.SysName, "edge-9");     // one SET, typed by the MIB, awaited
        Console.WriteLine($"sysName.0 is now {now}");
        #endregion
        return new Varbind(SnmpV2Mib.SysName.Instance.ToOid(), SnmpValue.OctetString("edge-9"));
    }

    public static async Task RefusedAsync(ISnmpChannel channel, Varbind newName)
    {
        #region write-safely-refused
        try
        {
            await foreach (SnmpVariableSample _ in channel.SetAsync([newName])) { }
        }
        catch (SnmpErrorException refused)
        {
            Console.WriteLine($"the agent refused: {refused.Message}");
        }
        #endregion
    }

    public static async Task OnePduAsync(ISnmpChannel channel)
    {
        #region write-safely-one-pdu
        await foreach (SnmpVariableSample _ in channel.SetAsync(
        [
            new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("edge-9")),
            new Varbind(Oid.Parse("1.3.6.1.2.1.1.6.0"), SnmpValue.OctetString("DC1 rack A")),
        ])) { }
        #endregion
    }

    public static async Task ManyAsync(IFathomEnvironment environment)
    {
        #region write-safely-many
        try
        {
            IReadOnlyDictionary<string, string> contacts = await environment.SetAsync(SnmpV2Mib.SysContact, "noc@example.net");
            Console.WriteLine($"{contacts.Count} devices written");
        }
        catch (FathomSetException partly)
        {
            foreach ((string device, Exception why) in partly.Failures) Console.WriteLine($"{device}: {why.Message}");
            Console.WriteLine($"written: {string.Join(", ", partly.Written)}");
        }
        #endregion
    }

    public static async Task ReadOnlySiteAsync(IFathomEnvironment environment)
    {
        #region write-safely-read-only-site
        IFathomScope dallas = environment["dallas"].AsReadOnly();

        string name = await dallas["core-1"].GetAsync(SnmpV2Mib.SysName);               // reads as before
        try
        {
            await dallas["core-1"].SetAsync(SnmpV2Mib.SysName, "edge-9");               // refused, however far down
        }
        catch (SnmpRefusedException refused)
        {
            Console.WriteLine($"{name}: {refused.Message}");
        }
        #endregion
    }

    public static async Task ReadOnlyAsync(ISnmpChannelFactory factory, SnmpTarget target, Varbind newName)
    {
        #region write-safely-read-only
        ISnmpChannel readOnly = factory.Create(target).AsReadOnly();

        try
        {
            await foreach (SnmpVariableSample _ in readOnly.SetAsync([newName])) { }
        }
        catch (SnmpRefusedException refused)
        {
            Console.WriteLine(refused.Message);
        }
        #endregion
    }

    public static async Task SubtreeAsync(ISnmpChannelFactory factory, SnmpTarget target)
    {
        #region write-safely-subtree
        ISnmpChannel confined = factory.Create(target).WithinSubtree("system");

        try
        {
            await foreach (SnmpVariableSample _ in confined.WalkAsync("ifTable")) { }
        }
        catch (SnmpRefusedException refused)
        {
            Console.WriteLine(refused.Message);
        }
        #endregion
    }

    public static IServiceCollection EveryChannel(IServiceCollection services)
    {
        #region write-safely-every-channel
        services.AddFathom().AddSnmpChannelDecorator(channel => channel.AsReadOnly());
        #endregion
        return services;
    }
}
