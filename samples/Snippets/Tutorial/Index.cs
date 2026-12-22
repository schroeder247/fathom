// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
// The page's list serves every step, so it names Fathom.Mibs, which only the steps after this one use.
#pragma warning disable IDE0005
#region tutorial-index-usings
using System.Net;
using Fathom;
using Fathom.Mibs;
using Fathom.Snmp;
#endregion
#pragma warning restore IDE0005

namespace Snippets.Tutorial;

// docfx/articles/tutorial/index.md: the three devices every step of the tutorial runs against.
internal static class Index
{
    public static async Task SetupAsync(Func<Task> steps)
    {
        #region tutorial-index-setup
        static ISnmpListener Serve(string name, int port, int interfaces, int status = 1)
        {
            var varbinds = new List<Varbind>
            {
                new(Oid.Parse("1.3.6.1.2.1.1.1.0"), SnmpValue.OctetString($"lab switch {name}")),
                new(Oid.Parse("1.3.6.1.2.1.1.3.0"), SnmpValue.TimeTicks(123456)),
                new(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString(name)),
                new(Oid.Parse("1.3.6.1.2.1.2.1.0"), SnmpValue.Integer(interfaces)),
                new(Oid.Parse("1.3.6.1.4.1.99999.7.2.1.3.1.1"), SnmpValue.Gauge32(4200)),   // a vendor's object, ACME-FAN-MIB (step 3)
                new(Oid.Parse("1.3.6.1.4.1.99999.7.2.1.3.1.2"), SnmpValue.Gauge32(3900)),
            };
            for (int i = 1; i <= interfaces; i++)
            {
                varbinds.Add(new Varbind(Oid.Parse($"1.3.6.1.2.1.2.2.1.1.{i}"), SnmpValue.Integer(i)));
                varbinds.Add(new Varbind(Oid.Parse($"1.3.6.1.2.1.2.2.1.2.{i}"), SnmpValue.OctetString($"eth{i - 1}")));
                varbinds.Add(new Varbind(Oid.Parse($"1.3.6.1.2.1.2.2.1.8.{i}"), SnmpValue.Integer(status)));      // ifOperStatus: 1 is up, 2 is down
                varbinds.Add(new Varbind(Oid.Parse($"1.3.6.1.2.1.2.2.1.10.{i}"), SnmpValue.Counter32((uint)(1000 * i + port))));
            }
            return SnmpVariableSet.From(varbinds, SnmpMib.Default).Serve(new IPEndPoint(IPAddress.Loopback, port), community: "public");
        }

        await using ISnmpListener core1 = Serve("core-1", 17161, interfaces: 2);
        await using ISnmpListener core2 = Serve("core-2", 17162, interfaces: 3);
        await using ISnmpListener edge1 = Serve("edge-1", 17163, interfaces: 1, status: 2);
        #endregion
        await steps();
    }
}
