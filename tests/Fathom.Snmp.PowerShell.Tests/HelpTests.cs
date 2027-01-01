// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace Fathom.PowerShell.Tests;

/// <summary>
/// <b>Get-Help says what the page says.</b> The module ships the help tools/build-help.ps1 compiles from
/// docfx/powershell with platyPS. A page edited without running it would leave the prompt teaching the old
/// text, so every cmdlet's synopsis and example count, and about_Fathom, are compared with their pages.
/// </summary>
public sealed partial class HelpTests
{
    private static readonly Regex Synopsis = new(@"## SYNOPSIS\s+(?<text>.+?)\r?\n", RegexOptions.Compiled, TimeSpan.FromSeconds(5));
    private static readonly Regex Example = new(@"^### EXAMPLE \d+", RegexOptions.Compiled | RegexOptions.Multiline, TimeSpan.FromSeconds(5));

    /// <summary>Every cmdlet's help is its page: the synopsis word for word, and every example.</summary>
    [Fact]
    public void Get_Help_for_every_cmdlet_is_its_page()
    {
        using var shell = System.Management.Automation.PowerShell.Create(InitialSessionState.CreateDefault());
        shell.AddCommand("Import-Module").AddParameter("Name", Manifest()).AddParameter("PassThru");
        var module = (PSModuleInfo)shell.Invoke().Single().BaseObject;
        List<string> stale = [];
        foreach (string cmdlet in module.ExportedCmdlets.Keys.Order(StringComparer.Ordinal))
        {
            string page = File.ReadAllText(Path.Combine(Root(), "docfx", "powershell", cmdlet + ".md"));
            shell.Commands.Clear();
            PSObject help = shell.AddCommand("Get-Help").AddParameter("Name", cmdlet).AddParameter("Full").Invoke().Single();
            string synopsis = help.Properties["Synopsis"].Value?.ToString()?.Trim() ?? "";
            string expected = Synopsis.Match(page).Groups["text"].Value.Trim();
            if (synopsis != expected) stale.Add($"{cmdlet}: synopsis '{synopsis}' but the page says '{expected}'");
            int examples = (help.Properties["examples"]?.Value as PSObject)?.Properties["example"]?.Value is { } e
                ? (e is object[] many ? many.Length : 1) : 0;
            int pageExamples = Example.Count(page);
            if (examples != pageExamples) stale.Add($"{cmdlet}: {examples} examples in Get-Help but {pageExamples} on the page");
        }
        Assert.True(stale.Count == 0, "the shipped help is stale; run ./tools/build-help.ps1:\n" + string.Join('\n', stale));
    }

    /// <summary>
    /// <b>L9.</b> An example reads as Get-Help's own: the code in the example's code, what it printed and why in its
    /// remarks — no markdown fences (<c>```powershell</c>, <c>```Output</c>) and no placeholder characters, which
    /// platyPS copied through from the page. The code is the page's code block, word for word.
    /// </summary>
    [Fact]
    public void Get_Help_examples_are_code_and_remarks_without_markdown()
    {
        using var shell = System.Management.Automation.PowerShell.Create(InitialSessionState.CreateDefault());
        shell.AddCommand("Import-Module").AddParameter("Name", Manifest()).AddParameter("PassThru");
        var module = (PSModuleInfo)shell.Invoke().Single().BaseObject;
        List<string> wrong = [];
        foreach (string cmdlet in module.ExportedCmdlets.Keys.Order(StringComparer.Ordinal))
        {
            string page = File.ReadAllText(Path.Combine(Root(), "docfx", "powershell", cmdlet + ".md")).ReplaceLineEndings("\n");
            string[] blocks = [.. CodeBlock().Matches(page).Select(match => match.Groups["code"].Value.Trim())];
            shell.Commands.Clear();
            PSObject help = shell.AddCommand("Get-Help").AddParameter("Name", cmdlet).AddParameter("Full").Invoke().Single();
            object? examples = (help.Properties["examples"]?.Value as PSObject)?.Properties["example"]?.Value;
            PSObject[] each = examples switch { object[] many => [.. many.Cast<PSObject>()], PSObject one => [one], _ => [] };
            for (int i = 0; i < each.Length; i++)
            {
                string code = each[i].Properties["code"]?.Value?.ToString()?.ReplaceLineEndings("\n").Trim() ?? "";
                string remarks = string.Join('\n', (each[i].Properties["remarks"]?.Value as object[] ?? []).Select(para => (para as PSObject)?.Properties["Text"]?.Value?.ToString()));
                string introduction = string.Join('\n', (each[i].Properties["introduction"]?.Value as object[] ?? []).Select(para => (para as PSObject)?.Properties["Text"]?.Value?.ToString()));
                string all = code + remarks + introduction;
                if (all.Contains("```", StringComparison.Ordinal) || all.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')))
                    wrong.Add($"{cmdlet} example {i + 1}: markdown or a control character in the help");
                if (i < blocks.Length && code != blocks[i])
                    wrong.Add($"{cmdlet} example {i + 1}: the code is not the page's block");
                if (remarks.Length == 0) wrong.Add($"{cmdlet} example {i + 1}: no remarks");
            }
        }

        Assert.True(wrong.Count == 0, string.Join('\n', wrong));
    }

    [GeneratedRegex(@"### EXAMPLE \d+\s+(?:<!-- not run:[^\n]*\n)?```powershell\n(?<code>.*?)\n```", RegexOptions.Singleline, 5000)]
    private static partial Regex CodeBlock();

    /// <summary>about_Fathom ships with the module and is the page's text.</summary>
    [Fact]
    public void Get_Help_about_Fathom_is_its_page()
    {
        string shipped = File.ReadAllText(Path.Combine(Path.GetDirectoryName(Manifest())!, "en-US", "about_Fathom.help.txt"));
        string[] page = [.. File.ReadAllLines(Path.Combine(Root(), "docfx", "powershell", "about_Fathom.md"))
            .Where(line => !line.StartsWith("<!-- examples:", StringComparison.Ordinal) && !line.StartsWith("```", StringComparison.Ordinal))];
        Assert.Equal(string.Join('\n', page).Trim(), shipped.ReplaceLineEndings("\n").Trim());
        using var shell = System.Management.Automation.PowerShell.Create(InitialSessionState.CreateDefault());
        shell.AddCommand("Import-Module").AddParameter("Name", Manifest());
        shell.AddStatement().AddCommand("Get-Help").AddParameter("Name", "about_Fathom");
        Assert.Contains("THE LAB THE EXAMPLES RUN AGAINST", string.Join('\n', shell.Invoke().Select(o => o.ToString())), StringComparison.Ordinal);
    }

    private static string Manifest() => Path.Combine(Path.GetDirectoryName(typeof(GetSnmpValueCommand).Assembly.Location)!, "Fathom.Snmp.psd1");

    private static string Root()
    {
        var here = new DirectoryInfo(AppContext.BaseDirectory);
        while (here is not null && !Directory.Exists(Path.Combine(here.FullName, "docfx"))) here = here.Parent;
        return here?.FullName ?? throw new InvalidOperationException("no repository root above " + AppContext.BaseDirectory);
    }

    [Fact]
    public void Key_derivation_help_accepts_a_secure_passphrase_and_preserves_pipeline_binding()
    {
        string path = Path.Combine(Root(), "src", "Fathom.Snmp.PowerShell", "en-US", "Fathom.Snmp.PowerShell.dll-Help.xml");
        XDocument help = XDocument.Parse(File.ReadAllText(path));
        XNamespace command = "http://schemas.microsoft.com/maml/dev/command/2004/10";
        XNamespace maml = "http://schemas.microsoft.com/maml/2004/10";
        XElement derive = Assert.Single(help.Descendants(command + "command"),
            item => item.Element(command + "details")?.Element(command + "name")?.Value == "ConvertTo-SnmpUsmKey");
        string[] inputs = [.. derive.Descendants(command + "inputType").Descendants(maml + "name").Select(name => name.Value)];
        Assert.Contains(typeof(System.Security.SecureString).FullName!, inputs);
        Assert.DoesNotContain(typeof(string).FullName!, inputs);
        XElement[] passphrases = [.. derive.Descendants(command + "parameter")
            .Where(parameter => parameter.Element(maml + "name")?.Value == "Passphrase")];
        Assert.True(passphrases.Length >= 2);
        Assert.All(passphrases, parameter => Assert.Contains("ByValue", parameter.Attribute("pipelineInput")?.Value, StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("Import-SnmpMib", "Path", "LiteralPath")]
    [InlineData("Watch-SnmpValue", "Watch", "Target")]
    [InlineData("Find-SnmpDevice", "Hops", "Network")]
    public void Help_keeps_distinct_parameter_sets_separate(string name, string first, string second)
    {
        string path = Path.Combine(Root(), "src", "Fathom.Snmp.PowerShell", "en-US", "Fathom.Snmp.PowerShell.dll-Help.xml");
        XDocument help = XDocument.Parse(File.ReadAllText(path));
        XNamespace command = "http://schemas.microsoft.com/maml/dev/command/2004/10";
        XNamespace maml = "http://schemas.microsoft.com/maml/2004/10";
        XElement cmdlet = Assert.Single(help.Descendants(command + "command"),
            item => item.Element(command + "details")?.Element(command + "name")?.Value == name);
        var forms = cmdlet.Descendants(command + "syntaxItem").Select(item =>
            item.Elements(command + "parameter").Select(parameter => parameter.Element(maml + "name")!.Value).ToArray());
        Assert.Collection(forms,
            parameters => { Assert.Contains(first, parameters); Assert.DoesNotContain(second, parameters); },
            parameters => { Assert.Contains(second, parameters); Assert.DoesNotContain(first, parameters); });
    }
}
