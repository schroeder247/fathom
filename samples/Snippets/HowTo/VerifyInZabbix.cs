// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom;

namespace Snippets.HowTo;

// docfx/articles/how-to/verify-in-zabbix.md: a plan exported, imported into Zabbix, and compared with Fathom's read.
internal static class VerifyInZabbix
{
    public static string ExportThePlan(SnmpMib mib)
    {
        #region verify-in-zabbix-export-the-plan
        var plan = new FathomPollPlan([mib.Reference("sysUpTime"), mib.Reference("sysName"), mib.Reference("ifTable")], TimeSpan.FromSeconds(30));
        string yaml = new ZabbixTemplateExporter("Fathom lab round-trip", "Templates/Fathom lab").Export(plan, mib);
        #endregion
        return yaml;
    }
}
