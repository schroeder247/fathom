// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom.Snmp;

namespace Snippets.Parts;

// docfx/articles/parts/01-values-and-targets.md: the smallest parts, values with no socket behind them.
internal static class ValuesAndTargets
{
    public static void Values()
    {
        #region parts-values
        Oid sysName = Oid.Parse("1.3.6.1.2.1.1.5.0");
        var varbind = new Varbind(sysName, SnmpValue.OctetString("core-1"));
        SnmpValue speed = SnmpValue.Gauge32(4200);

        Console.WriteLine($"{varbind.Oid} = {varbind.Value.As<string>()}");
        Console.WriteLine($"{speed.Type} {speed.As<uint>()}, over 4000: {speed > 4000}");
        #endregion
    }

    public static SnmpTarget Target()
    {
        #region parts-target
        var target = new SnmpTarget { Name = "core-1", EndPoint = IPEndPoint.Parse("127.0.0.1:17161"), Community = "public" };
        Console.WriteLine($"{target.Name} {target.Version} {target.Community}");
        #endregion
        return target;
    }

    public static void TargetV3()
    {
        #region parts-target-v3
        var secure = new SnmpTarget
        {
            Name = "core-2",
            EndPoint = IPEndPoint.Parse("127.0.0.1:17162"),
            User = new UsmUser { UserName = "monitor", Auth = AuthProtocol.HmacSha256, AuthPassword = "auth-secret", Priv = PrivProtocol.Aes128, PrivPassword = "priv-secret" },
        };
        Console.WriteLine($"{secure.Name} {secure.Version} {secure.User.UserName}");
        #endregion
    }
}
