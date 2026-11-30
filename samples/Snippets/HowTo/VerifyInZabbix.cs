// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom;

namespace Snippets.HowTo;

// docfx/articles/how-to/verify-in-zabbix.md: a plan exported, imported into Zabbix, and compared with Fathom's read.
internal static class VerifyInZabbix
{
    public static string ExportThePlan(SnmpMib mib)
    {
        #region verify-in-zabbix-export-the-plan
        var plan = new FathomPollPlan([mib.Reference("sysUpTime.0"), mib.Reference("sysName.0"), mib.Reference("ifTable")], TimeSpan.FromSeconds(30));
        string yaml = new ZabbixTemplateExporter("Fathom lab round-trip", "Templates/Fathom lab").Export(plan, mib);
        #endregion
        return yaml;
    }
}
