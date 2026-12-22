// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.ObjectModel;
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Fathom.Samples.Lab;
using Xunit;

namespace Fathom.PowerShell.Tests;

/// <summary>
/// <b>A PowerShell example on a page is a script that runs, and the output under it is what it printed.</b>
/// Every page that carries the <see cref="Marker"/> has each of its <c>```powershell</c> blocks run, in order
/// and in one runspace, against the lab <c>samples/Lab</c> serves (<see cref="LabDevices"/>), and the
/// <c>```Output</c> block under it compared with what the block wrote. A page can no longer show a cmdlet
/// that was renamed, a parameter that was removed, or output the code stopped producing.
/// </summary>
/// <remarks>
/// <para>
/// The lab listens on ports of its own here; the page says <c>127.0.0.1:1161</c> and <c>127.0.0.1:1162</c>, as
/// <c>dotnet run --project samples/Lab</c> does, and the two are swapped on the way in and out. Round trips and
/// clock times differ run to run, so they compare as their shape, and runs of spaces as one, so a column a
/// character wider still matches.
/// </para>
/// <para>
/// <c>FATHOM_DOCS_WRITE=1</c> writes what each block printed into its <c>Output</c> block instead of comparing
/// — the way a page's output is made, so no output on a page is typed by hand. Review the diff it leaves.
/// <c>FATHOM_DOCS_PAGE=Get-SnmpValue.md</c> runs that one page alone. A block with <c>&lt;!-- not run: why --&gt;</c>
/// on the line above it is shown and not run — the install steps, which a test cannot take — and says why.
/// </para>
/// <para>
/// The page rules of <c>design/DOCS-PLAN.md</c> §5 are checked over each block's syntax tree too: full command
/// and parameter names, no positional parameters to a Fathom cmdlet, no backtick continuations.
/// </para>
/// <para>
/// The examples run on their own (<see cref="DocumentationIsolation"/>). Their timeout is the lab's two seconds, two
/// attempts, which the pages print, so unlike the suite's other loopback facts they cannot be given a longer one;
/// beside the module's other tests, a synchronous host each, the in-process lab missed that budget on macOS in the
/// nightly Repeat run.
/// </para>
/// </remarks>
[Collection(nameof(DocumentationIsolation))]
public sealed class DocumentationExampleTests
{
    /// <summary>The line that opts a page in: its examples run against the lab, so the build runs them.</summary>
    public const string Marker = "<!-- examples: run against samples/Lab by DocumentationExampleTests -->";

    private const string LabCore1 = "127.0.0.1:1161";
    private const string LabCore2 = "127.0.0.1:1162";

    private static readonly bool Write = Environment.GetEnvironmentVariable("FATHOM_DOCS_WRITE") == "1";

    private static readonly Regex Duration = new(@"\b\d{2}:\d{2}:\d{2}\.\d{1,7}\b", RegexOptions.Compiled, TimeSpan.FromSeconds(5));
    private static readonly Regex ClockTime = new(@"\b\d{1,4}[-/]\d{1,2}[-/]\d{1,4}[ T]\d{1,2}:\d{2}:\d{2}(?:\.\d+)?(?: ?[AP]M)?(?: ?(?:Z|[+-]\d{2}:\d{2}))?", RegexOptions.Compiled, TimeSpan.FromSeconds(5));
    private static readonly Regex Fired = new(@" at \d{4}-\d\d-\d\dT[\d:.]+[+-]\d\d:\d\d$", RegexOptions.Compiled, TimeSpan.FromSeconds(5));
    private static readonly Regex Spaces = new(@"[ \t]+", RegexOptions.Compiled, TimeSpan.FromSeconds(5));

    // A path as PowerShell prints it on Windows: .\folder\file, or a drive's (C:\..., Fathom:\...). Only these tokens.
    private static readonly Regex WindowsPath = new(@"(?<![\w\\])(?:\.{1,2}|[A-Za-z][A-Za-z0-9]*:)\\[^\s""')]*", RegexOptions.Compiled, TimeSpan.FromSeconds(5));

    /// <summary>
    /// The pages write paths with <c>/</c>, which PowerShell accepts on every OS and most readers type; on Windows
    /// PowerShell prints them back with <c>\</c>. The comparison is neutral about that one difference, in path
    /// tokens only, so a backslash anywhere else in the output still has to match the page.
    /// </summary>
    private static string Separators(string printed)
        => OperatingSystem.IsWindows() ? WindowsPath.Replace(printed, path => path.Value.Replace('\\', '/')) : printed;

    /// <summary>The pages that opted in, relative to the repository root.</summary>
    public static TheoryData<string> Pages() => [.. TestedPages()];

    private static List<string> TestedPages()
    {
        string root = Root();
        return [.. Directory.EnumerateFiles(Path.Combine(root, "docfx"), "*.md", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}_site{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Append(Path.Combine(root, "README.md"))                                  // the repository's front page, its quickstart
            .Where(file => File.ReadAllText(file).Contains(Marker, StringComparison.Ordinal))
            .Where(file => Environment.GetEnvironmentVariable("FATHOM_DOCS_PAGE") is not { Length: > 0 } only
                        || Path.GetFileName(file).Equals(only, StringComparison.OrdinalIgnoreCase))
            .Select(file => Path.GetRelativePath(root, file).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)];
    }

    /// <summary>
    /// Every PowerShell page runs: the guide, its quickstart, the cookbook, about_Fathom and every cmdlet's
    /// reference page. A page that stops opting in is a deliberate edit here.
    /// </summary>
    [Fact]
    public void Every_powershell_page_runs_its_examples()
    {
        HashSet<string> tested = [.. TestedPages()];
        string root = Root();
        IEnumerable<string> guide = Directory.EnumerateFiles(Path.Combine(root, "docfx", "articles", "powershell"), "*.md")
            .Select(file => Path.GetRelativePath(root, file).Replace('\\', '/'));
        List<string> missing = [.. guide.Append("docfx/articles/get-started/quickstart-powershell.md").Append("docfx/powershell/about_Fathom.md").Append("README.md")
            .Where(page => !tested.Contains(page)).Order(StringComparer.Ordinal)];
        using var shell = System.Management.Automation.PowerShell.Create(InitialSessionState.CreateDefault());
        shell.AddCommand("Import-Module").AddParameter("Name", Manifest()).AddParameter("PassThru");
        var module = (PSModuleInfo)shell.Invoke().Single().BaseObject;
        foreach (string cmdlet in module.ExportedCmdlets.Keys.Order(StringComparer.Ordinal))
        {
            string page = $"docfx/powershell/{cmdlet}.md";
            if (!tested.Contains(page)) missing.Add(page);
        }
        Assert.True(missing.Count == 0, "pages whose examples do not run: " + string.Join(", ", missing));
    }

    /// <summary>
    /// No PowerShell page reaches past the cmdlets into the SDK's types: a <c>[Fathom.…]</c> literal in a page means a
    /// cmdlet is missing, and the fix is the cmdlet, not a note on the page.
    /// </summary>
    [Fact]
    public void No_powershell_page_needs_an_sdk_type_literal()
    {
        string root = Root();
        List<string> found = [.. Directory.EnumerateFiles(Path.Combine(root, "docfx"), "*.md", SearchOption.AllDirectories)
            .Append(Path.Combine(root, "README.md"))
            .Where(file => File.ReadAllText(file).Contains(Marker, StringComparison.Ordinal))
            .SelectMany(file => File.ReadLines(file)
                .Select((line, index) => (line, number: index + 1))
                .Where(read => read.line.Contains("[Fathom.", StringComparison.Ordinal))
                .Select(read => $"{Path.GetRelativePath(root, file).Replace('\\', '/')}:{read.number}"))
            .Order(StringComparer.Ordinal)];
        Assert.True(found.Count == 0, "[Fathom.…] type literals, each a cmdlet to write: " + string.Join(", ", found));
    }

    /// <summary>
    /// No page's output is a parameter the pipeline bound to nothing (beta DOCS-001): a page showed that error as its
    /// example's output, and the comparison above passed on it. An error a page means to show is the cmdlet's own words.
    /// </summary>
    [Fact]
    public void No_page_shows_a_pipeline_binding_failure_as_its_output()
    {
        string root = Root();
        List<string> found = [.. TestedPages()
            .SelectMany(page => File.ReadLines(Path.Combine(root, page))
                .Select((line, index) => (line, number: index + 1))
                .Where(read => read.line.Contains("The argument is null, empty", StringComparison.Ordinal))
                .Select(read => $"{page}:{read.number}"))
            .Order(StringComparer.Ordinal)];
        Assert.True(found.Count == 0, "a piped parameter bound to nothing, shown as a page's output: " + string.Join(", ", found));
    }

    /// <summary>Run every example on the page against the lab and compare what it printed with the page.</summary>
    /// <param name="page">The page, relative to the repository root.</param>
    [Theory]
    [MemberData(nameof(Pages))]
    public async Task The_examples_on_the_page_print_what_the_page_says(string page)
    {
        string path = Path.Combine(Root(), page);
        // In LF whatever the checkout did: .gitattributes keeps text LF, and a page edited on Windows still parses.
        string text = (await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken)).ReplaceLineEndings("\n");
        List<Example> examples = Parse(text);
        Assert.NotEmpty(examples);

        (ISnmpListener core1, ISnmpListener core2) = LabDevices.Serve(new IPEndPoint(IPAddress.Loopback, 0), new IPEndPoint(IPAddress.Loopback, 0));
        string folder = Directory.CreateTempSubdirectory("fathom-docs-").FullName;
        try
        {
            string actual1 = core1.EndPoint.ToString(), actual2 = core2.EndPoint.ToString();
            string In(string s) => s.Replace(LabCore1, actual1, StringComparison.Ordinal).Replace(LabCore2, actual2, StringComparison.Ordinal);
            // The working folder is the reader's current folder: a path beneath it reads as ./more-mibs, not a temp path.
            string Out(string s) => Separators(s.Replace(actual1, LabCore1, StringComparison.Ordinal).Replace(actual2, LabCore2, StringComparison.Ordinal)
                .Replace("/private" + folder, ".", StringComparison.Ordinal).Replace(folder, ".", StringComparison.Ordinal));

            // The reader's working folder: the repository, with the lab's configuration where the pages say it is.
            Directory.CreateDirectory(Path.Combine(folder, "samples", "Lab"));
            await File.WriteAllTextAsync(Path.Combine(folder, "samples", "Lab", "lab.yaml"), In(await File.ReadAllTextAsync(Path.Combine(Root(), "samples", "Lab", "lab.yaml"), TestContext.Current.CancellationToken)), TestContext.Current.CancellationToken);

            InitialSessionState state = InitialSessionState.CreateDefault();
            state.ImportPSModule(Manifest());
            var host = new DocumentationHost();
            using Runspace runspace = RunspaceFactory.CreateRunspace(host, state);
            runspace.Open();
            runspace.SessionStateProxy.Path.SetLocation(folder);
            if (!page.EndsWith("cookbook.md", StringComparison.Ordinal))
            {
                // A reference page's examples start where about_Fathom says they do: the lab's configuration set.
                Invoke(runspace, host, "Set-FathomContext -Path ./samples/Lab/lab.yaml");
            }

            List<string> failures = [];
            var rewritten = new StringBuilder(text);
            int shift = 0;
            foreach (Example example in examples)
            {
                foreach (string rule in Rules(runspace, example.Code)) failures.Add($"line {example.Line}: {rule}");
                string printed = Out(Invoke(runspace, host, In(example.Code)));
                if (Write)
                {
                    string block = "```Output\n" + printed + "\n```";
                    if (example.Output is { } output)
                    {
                        rewritten.Remove(output.Start + shift, output.Length).Insert(output.Start + shift, block);
                        shift += block.Length - output.Length;
                    }
                    else if (printed.Length > 0)
                    {
                        rewritten.Insert(example.End + shift, "\n\n" + block);
                        shift += block.Length + 2;
                    }
                    continue;
                }
                if (example.Output is null)
                {
                    if (printed.Length > 0) failures.Add($"line {example.Line}: prints but the page shows no Output block:\n{printed}");
                    continue;
                }
                if (Normalize(printed) != Normalize(example.Output.Value.Text))
                    failures.Add($"line {example.Line}: printed\n{printed}\n--- but the page says\n{example.Output.Value.Text}");
            }
            if (Write) await File.WriteAllTextAsync(path, rewritten.ToString(), TestContext.Current.CancellationToken);
            Assert.True(failures.Count == 0, $"{page}:\n\n" + string.Join("\n\n", failures));
        }
        finally
        {
            await core1.DisposeAsync();
            await core2.DisposeAsync();
            Directory.Delete(folder, recursive: true);
        }
    }

    private readonly record struct Span(int Start, int Length, string Text);

    private sealed record Example(int Line, string Code, int End, Span? Output);

    /// <summary>The <c>```powershell</c> blocks of a page, each with the <c>```Output</c> block under it, if any.</summary>
    private static List<Example> Parse(string text)
    {
        List<Example> examples = [];
        int at = 0;
        while ((at = text.IndexOf("```powershell\n", at, StringComparison.Ordinal)) >= 0)
        {
            int codeStart = at + "```powershell\n".Length;
            int codeEnd = text.IndexOf("\n```", codeStart - 1, StringComparison.Ordinal);
            string code = text[codeStart..codeEnd];
            int end = codeEnd + "\n```".Length;
            int line = text[..at].Count(c => c == '\n') + 1;
            Span? output = null;
            int next = end;
            while (next < text.Length && text[next] == '\n') next++;
            if (string.CompareOrdinal(text, next, "```Output\n", 0, "```Output\n".Length) == 0)
            {
                int bodyStart = next + "```Output\n".Length;
                int bodyEnd = text.IndexOf("\n```", bodyStart - 1, StringComparison.Ordinal);
                int blockEnd = bodyEnd + "\n```".Length;
                output = new Span(next, blockEnd - next, bodyStart > bodyEnd ? "" : text[bodyStart..bodyEnd]);
                end = blockEnd;
            }
            // A block the line above marks <!-- not run: why --> is shown, not run: installing the module, say.
            string before = text[..at].TrimEnd('\n');
            bool skipped = before[(before.LastIndexOf('\n') + 1)..].StartsWith("<!-- not run:", StringComparison.Ordinal);
            if (!skipped) examples.Add(new Example(line, code, end, output));
            at = end;
        }
        return examples;
    }

    /// <summary>Run a block as the console would show it: what it wrote to the host (a <c>-WhatIf</c> line), its output formatted, then its errors in the console's concise form.</summary>
    private static string Invoke(Runspace runspace, DocumentationHost host, string code)
    {
        using var shell = System.Management.Automation.PowerShell.Create();
        shell.Runspace = runspace;
        shell.AddScript(code).AddCommand("Out-String").AddParameter("Width", 110);
        var text = new StringBuilder();
        try
        {
            foreach (PSObject item in shell.Invoke()) text.Append(item);
        }
        catch (RuntimeException e)
        {
            text.Append('\n').Append(Concise(e.ErrorRecord));
        }
        text.Insert(0, host.Take());
        // A rule that fired is said by whichever cmdlet runs next, at the instant it fired: when that is depends on when
        // the lab was polled, so it is never part of what an example prints (page 12 tells the reader to expect it).
        foreach (WarningRecord warning in shell.Streams.Warning.Where(said => !Fired.IsMatch(said.Message))) text.Append("\nWARNING: ").Append(warning.Message);
        foreach (ErrorRecord error in shell.Streams.Error) text.Append('\n').Append(Concise(error));
        return string.Join('\n', text.ToString().ReplaceLineEndings("\n").Split('\n').Select(l => l.TrimEnd())).Trim('\n');
    }

    private static string Concise(ErrorRecord error) =>
        (error.InvocationInfo?.MyCommand?.Name is { Length: > 0 } name ? name + ": " : "") + (error.ErrorDetails?.Message ?? error.Exception.Message);

    private static string Normalize(string text)
    {
        string masked = ClockTime.Replace(Duration.Replace(text.ReplaceLineEndings("\n"), "<duration>"), "<time>");
        return string.Join('\n', masked.Split('\n').Select(l => Spaces.Replace(l, " ").Trim()).Where(l => l.Length > 0));
    }

    /// <summary>DOCS-PLAN §5, over the block's syntax tree: what a reader copies is the long, unambiguous form.</summary>
    private static Collection<string> Rules(Runspace runspace, string code)
    {
        Collection<string> broken = [];
        if (Regex.IsMatch(code, @"`\r?\n", RegexOptions.None, TimeSpan.FromSeconds(5))) broken.Add("a backtick continuation; splat the parameters instead");
        using var shell = System.Management.Automation.PowerShell.Create();
        shell.Runspace = runspace;
        shell.AddScript(RulesScript).AddArgument(code);
        foreach (PSObject finding in shell.Invoke()) broken.Add(finding.ToString());
        return broken;
    }

    private const string RulesScript = """
        param([string] $Code)
        $ast = [System.Management.Automation.Language.Parser]::ParseInput($Code, [ref] $null, [ref] $null)
        foreach ($command in $ast.FindAll({ $args[0] -is [System.Management.Automation.Language.CommandAst] }, $true)) {
            $name = $command.GetCommandName()
            if (-not $name) { continue }
            $info = Get-Command -Name $name -ErrorAction Ignore
            if (-not $info) { continue }
            if ($info.CommandType -eq 'Alias') { "'$name' is an alias; write '$($info.ResolvedCommandName)'"; continue }
            if ($info.Name -cne $name) { "'$name' is written '$($info.Name)'" }
            $elements = $command.CommandElements
            for ($i = 1; $i -lt $elements.Count; $i++) {
                $element = $elements[$i]
                if ($element -is [System.Management.Automation.Language.CommandParameterAst]) {
                    $parameter = $info.Parameters.Values | Where-Object { $_.Name -eq $element.ParameterName } | Select-Object -First 1
                    if (-not $parameter) {
                        $common = [System.Management.Automation.Cmdlet]::CommonParameters + [System.Management.Automation.Cmdlet]::OptionalCommonParameters
                        if ($common -notcontains $element.ParameterName) { "$($info.Name): -$($element.ParameterName) is not a parameter's full name" }
                        continue
                    }
                    if ($parameter.Name -cne $element.ParameterName) { "$($info.Name): -$($element.ParameterName) is written -$($parameter.Name)" }
                    if (-not $element.Argument -and $parameter.ParameterType -ne [switch]) { $i++ }
                }
                elseif ($element -is [System.Management.Automation.Language.VariableExpressionAst] -and $element.Splatted) {
                    continue
                }
                elseif ($info.ModuleName -eq 'Fathom') {
                    "$($info.Name): '$($element.Extent.Text)' is positional; name its parameter"
                }
            }
        }
        """;

    private static string Manifest() => Path.Combine(Path.GetDirectoryName(typeof(GetSnmpValueCommand).Assembly.Location)!, "Fathom.Snmp.psd1");

    private static string Root()
    {
        var here = new DirectoryInfo(AppContext.BaseDirectory);
        while (here is not null && !Directory.Exists(Path.Combine(here.FullName, "docfx"))) here = here.Parent;
        return here?.FullName ?? throw new InvalidOperationException("no repository root above " + AppContext.BaseDirectory);
    }
}

/// <summary>The pages fix the examples' timeout at the lab's own, so the examples run with no other test beside them.</summary>
[CollectionDefinition(nameof(DocumentationIsolation), DisableParallelization = true)]
public sealed class DocumentationIsolation;
