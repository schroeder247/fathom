// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom;
using Fathom.Snmp;

namespace Snippets.Tutorial;

// docfx/articles/tutorial/02-read-by-name.md: the corpus turns names into OIDs and back.
internal static class ReadByName
{
    public static SnmpMib Corpus()
    {
        #region tutorial-read-by-name-corpus
        SnmpMib mib = SnmpMib.Default;
        SnmpObjectReference sysName = mib.Reference("sysName.0");
        Console.WriteLine(sysName.Oid);
        Console.WriteLine(mib.Describe(Oid.Parse("1.3.6.1.2.1.2.2.1.10.3")));
        #endregion
        return mib;
    }

    public static async Task ReadAsync(ISnmpChannelFactory factory, SnmpTarget target)
    {
        #region tutorial-read-by-name-read
        await using ISnmpChannel channel = factory.Create(target);
        SnmpVariableSet system = await channel.ReadAsync(["sysName", "sysUpTime"]);
        Console.WriteLine($"{system.Get<string>("sysName")} up {system.Get<TimeSpan>("sysUpTime")}");
        #endregion
    }

    [ConfigurationExample("tutorial-read-by-name-vendor-module")]
    public static FathomConfiguration VendorModule()
    {
        #region tutorial-read-by-name-vendor-module
        FathomConfiguration configuration = new FathomConfiguration()
            .WithMibs(mibs => mibs.Directories.Add("/etc/fathom/mibs/cisco/**"));
        #endregion
        return configuration;
    }
}
