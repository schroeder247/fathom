// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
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

        Console.WriteLine((await asAdmin.ReadAsync(["ifNumber"])).Get<int>("ifNumber"));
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
}
