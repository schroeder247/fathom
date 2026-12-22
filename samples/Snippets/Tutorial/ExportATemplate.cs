// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom;
namespace Snippets.Tutorial;

// docfx/articles/tutorial/08-export-a-template.md: a plan as a Zabbix template, a variable set as a Prometheus module.
internal static class ExportATemplate
{
    public static (SnmpMib Mib, IFathomTargetNode Core) Start(FathomContext context, FathomEnvironment environment)
    {
        #region tutorial-export-a-template-start
        SnmpMib mib = context.Mib;
        IFathomTargetNode core = environment.Targets["core-1"];
        #endregion
        return (mib, core);
    }

    public static string Zabbix(SnmpMib mib)
    {
        #region tutorial-export-a-template-zabbix
        var plan = new FathomPollPlan([mib.Reference("sysUpTime"), mib.Reference("sysName"), mib.Reference("ifTable")], TimeSpan.FromSeconds(30));
        string yaml = new ZabbixTemplateExporter("Fathom lab round-trip", "Templates/Fathom lab").Export(plan, mib);
        Console.WriteLine(yaml);
        #endregion
        return yaml;
    }

    public static async Task<string> PrometheusAsync(IFathomTargetNode core, SnmpMib mib)
    {
        #region tutorial-export-a-template-prometheus
        SnmpVariableSet walked = await core.GetSubtreeAsync("system");
        string module = new PrometheusTemplateExporter("acme").Export(walked, mib);
        #endregion
        return module;
    }
}
