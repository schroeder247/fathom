// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom;
using Fathom.Snmp;

namespace Snippets.HowTo;

// docfx/articles/how-to/access-control.md: RFC 3415's three mappings as verbs on Vacm.
internal static class AccessControl
{
    public static SnmpVariableSet Values(SnmpMib mib)
    {
        #region access-control-values
        SnmpVariableSet values = SnmpVariableSet.From(
        [
            new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1")),   // sysName.0
            new Varbind(Oid.Parse("1.3.6.1.2.1.2.1.0"), SnmpValue.Integer(2)),                          // ifNumber.0
        ], mib);
        #endregion
        return values;
    }

    public static async Task<Vacm> TwoCommunitiesAsync(SnmpVariableSet values, ISnmpChannelFactory factory)
    {
        #region access-control-two-communities
        Vacm vacm = new Vacm()
            .AddCommunity("public", "readers")
            .AddCommunity("secret", "admins")
            .AddView("systemOnly", "1.3.6.1.2.1.1")
            .AddView("all", "1.3.6.1")
            .Grant("readers", readView: "systemOnly")
            .Grant("admins", readView: "all", writeView: "all");

        await using ISnmpListener listener = new SnmpAgent(values).WithVacm(vacm).Serve();

        ISnmpChannel asPublic = factory.Create(new SnmpTarget { Name = "public", EndPoint = listener.EndPoint, Community = "public" });
        ISnmpChannel asAdmin = factory.Create(new SnmpTarget { Name = "admin", EndPoint = listener.EndPoint, Community = "secret" });

        Console.WriteLine((await asAdmin.GetVariablesAsync(["ifNumber"])).Get<int>("ifNumber"));
        Console.WriteLine(await asPublic.WalkAsync("1.3.6.1.2.1").CountAsync());
        #endregion
        return vacm;
    }

    public static void Users(Vacm vacm)
    {
        #region access-control-users
        vacm.AddUser("ops", "admins");
        #endregion
    }

    public static void Views(SnmpMib mib)
    {
        #region access-control-views
        new Vacm()
            .AddView("noSecrets", view => view.Include("1.3.6.1.2.1").Exclude("1.3.6.1.2.1.1.4"))   // mib-2 without sysContact
            .AddView("counters", oid => mib.Describe(oid).Contains("Octets", StringComparison.Ordinal))
            .Exclude("noSecrets", "1.3.6.1.2.1.1.6");                                                // a carve-out added later
        #endregion
    }

    public static void Masks()
    {
        #region access-control-masks
        new Vacm().AddView("port3", view => view.Include("1.3.6.1.2.1.2.2.1.0.3", [0xFF, 0xA0]));     // every ifEntry column, interface 3
        #endregion
    }

    public static void Contexts()
    {
        #region access-control-contexts
        new Vacm()
            .AddUser("ops", "admins")
            .AddView("all", "1.3.6.1")
            .AddContext("tenant-a", "tenant-b")
            .Grant("admins", readView: "all")                                                         // the default context, any level
            .Grant("admins", readView: "all", writeView: "all", securityLevel: SnmpSecurityLevel.AuthPriv)
            .Grant("admins", readView: "all", context: "tenant-", contextMatch: VacmContextMatch.Prefix, securityModel: 3);
        #endregion
    }

    public static async Task NotifyAsync(ISnmpNotificationSender sender)
    {
        #region access-control-notify
        Vacm vacm = new Vacm()
            .AddCommunity("traps", "nms")
            .AddView("events", "1.3.6.1.6.3.1.1.5", "1.3.6.1.2.1.2")                                   // the standard traps, the interfaces
            .Grant("nms", notifyView: "events");
        bool sent = await sender.WithVacm(vacm).Trap(Oid.Parse("1.3.6.1.6.3.1.1.5.3")).SendAsync();   // false: withheld or unacknowledged
        #endregion
        Console.WriteLine(sent);
    }
}
