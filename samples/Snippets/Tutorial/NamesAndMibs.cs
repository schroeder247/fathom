// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom;
using Fathom.Snmp;

namespace Snippets.Tutorial;

// docfx/articles/tutorial/06-names-and-mibs.md: the corpus turns names into OIDs and back, and takes vendor modules.
internal static class NamesAndMibs
{
    public static SnmpMib Corpus()
    {
        #region tutorial-names-and-mibs-corpus
        SnmpMib mib = SnmpMib.Default;
        SnmpObjectReference sysName = mib.Reference("sysName.0");
        Console.WriteLine(sysName.Oid);
        Console.WriteLine(mib.Describe(Oid.Parse("1.3.6.1.2.1.2.2.1.10.3")));
        #endregion
        return mib;
    }

    [ConfigurationExample("tutorial-names-and-mibs-vendor-module")]
    public static FathomConfiguration VendorModule()
    {
        #region tutorial-names-and-mibs-vendor-module
        FathomConfiguration configuration = new FathomConfiguration()
            .WithMibs(mibs => mibs.Directories.Add("/etc/fathom/mibs/cisco/**"));
        #endregion
        return configuration;
    }
}
