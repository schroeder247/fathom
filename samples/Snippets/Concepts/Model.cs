// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom;
using Fathom.Snmp;

namespace Snippets.Concepts;

// docfx/articles/concepts/model.md: a value is f(target, oid, time), and every type is a slice of it.
internal static class Model
{
    public static Varbind Values()
    {
        #region model-values
        Oid oid = Oid.Parse("1.3.6.1.2.1.1.3.0");
        SnmpValue value = SnmpValue.TimeTicks(4200);
        var varbind = new Varbind(oid, value);
        Console.WriteLine(value.As<TimeSpan>());     // prints: 00:00:42
        #endregion
        return varbind;
    }

    public static async Task SetAndTableAsync(ISnmpChannel channel, SnmpMib mib)
    {
        #region model-set-and-table
        SnmpVariableSet read = await channel.ReadAsync(["sysName", "sysUpTime"]);
        Console.WriteLine(read.Get<string>("sysName"));                 // prints: core-1
        SnmpTable table = await channel.TableAsync("ifTable", mib);
        Console.WriteLine(table[0].Get<string>("ifDescr"));                // prints: eth0
        #endregion
    }
}
