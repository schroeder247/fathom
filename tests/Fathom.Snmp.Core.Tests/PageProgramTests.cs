// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A page followed top to bottom is one program that builds.</b> <see cref="SnippetTests"/> holds each block to a region
/// that compiles, but each region compiles inside a method of its own, so a page whose blocks declare one name twice, need a
/// <c>using</c> it never shows, or put a type before a statement passed there and failed the reader who pasted it. This puts
/// a page's blocks together the way the page tells its reader to (docfx/articles/tutorial/index.md, Setup): the <c>using</c>
/// lines first, what an earlier page contributes, the page's own blocks in order, its types last; and compiles that, with the
/// console template's implicit usings and nothing else. The two pages a newcomer starts from are also run, and must print the
/// outputs they show.
/// </summary>
public sealed partial class PageProgramTests
{
    // What a tutorial page starts from, as its Prerequisites say: the Setup, and for some pages step 2's configuration and context.
    private static readonly string[] Setup = ["tutorial-index-usings", "tutorial-index-setup"];
    private static readonly string[] Environment = [.. Setup, "tutorial-the-environment-configuration", "tutorial-the-environment-host"];

    [Theory]
    [InlineData("01-read-a-device.md", false)]
    [InlineData("02-the-environment.md", false)]
    [InlineData("03-your-mibs.md", false)]
    [InlineData("04-walk-and-tables.md", true)]
    [InlineData("05-watch.md", true)]
    [InlineData("06-configure-from-a-file.md", false)]
    [InlineData("07-serve-and-proxy.md", true)]
    [InlineData("08-export-a-template.md", true)]
    [InlineData("09-keep-history.md", true)]
    [InlineData("10-channels-by-hand.md", false)]
    public void A_tutorial_step_is_one_program_that_builds(string page, bool readsTheEnvironment)
    {
        IReadOnlyList<Block> blocks = Blocks("articles/tutorial/" + page);
        Dictionary<string, Block> earlier = Blocks("articles/tutorial/index.md").Concat(Blocks("articles/tutorial/02-the-environment.md")).ToDictionary(block => block.Name);

        Compiled(page, [.. (readsTheEnvironment ? Environment : Setup).Select(name => earlier[name]), .. blocks]);
    }

    [Fact]
    public Task The_quickstart_is_one_program_that_prints_what_it_shows() => RunsAsync("articles/get-started/quickstart.md", block => true);

    [Fact]
    public Task The_front_pages_example_is_one_program_that_prints_what_it_shows()
        => RunsAsync("index.md", block => !InAnApplication(block));

    [Fact]
    public void The_front_pages_application_is_one_program_that_builds()
        => Compiled("index.md, in an application", [.. Blocks("index.md").Where(InAnApplication)]);

    private static bool InAnApplication(Block block) => block.Name is "index-host-usings" or "index-in-an-application" or "index-inject-a-device";

    private static async Task RunsAsync(string page, Func<Block, bool> of)
    {
        string text = Text(page);
        string shown = string.Concat(Output().Matches(text).Select(output => output.Groups["text"].Value));
        Assert.NotEqual("", shown);

        // The page's port is a fixed one, and test projects run side by side: the program gets a port of its own.
        string port = FreePort.Next().ToString(System.Globalization.CultureInfo.InvariantCulture);
        Block[] blocks = [.. Blocks(page).Where(of).Select(block => block with { Code = block.Code.Replace("16161", port, StringComparison.Ordinal) })];
        Assembly program = Compiled(page, blocks);

        // The application host must actually resolve a target from the file the page supplies.
        // Use its own content root so concurrent tests never change the process working directory.
        DirectoryInfo? root = null;
        try
        {
            string[] args = [];
            if (page == "articles/get-started/quickstart.md")
            {
                Match file = AppSettings().Match(text);
                Assert.True(file.Success, "The hosted example needs appsettings.json.");
                root = Directory.CreateTempSubdirectory("fathom-quickstart-");
                await File.WriteAllTextAsync(Path.Combine(root.FullName, "appsettings.json"),
                    file.Groups["json"].Value.Replace("16161", port, StringComparison.Ordinal), TestContext.Current.CancellationToken);
                args = [$"--contentRoot={root.FullName}"];
            }
            var main = (Task)program.EntryPoint!.DeclaringType!.GetMethod("<Main>$", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [args])!;
            await main.WaitAsync(TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);
        }
        finally { root?.Delete(recursive: true); }

        var printed = (StringBuilder)program.GetType("PageConsole")!.GetField("Printed")!.GetValue(null)!;
        Assert.Equal(shown, printed.ToString());
    }

    // The program a reader has once every block is in place, compiled against what this test process itself runs on.
    private static Assembly Compiled(string page, IReadOnlyList<Block> blocks)
    {
        CSharpParseOptions parse = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Latest);
        var usings = new StringBuilder();
        var statements = new StringBuilder();
        var types = new StringBuilder();
        foreach (Block block in blocks)
        {
            CompilationUnitSyntax unit = CSharpSyntaxTree.ParseText(block.Code, parse).GetCompilationUnitRoot();
            (unit switch
            {
                { Usings.Count: > 0, Members.Count: 0 } => usings,
                { Members: [BaseTypeDeclarationSyntax, ..] } => types,
                _ => statements,
            }).Append(block.Code);
        }

        SyntaxTree program = CSharpSyntaxTree.ParseText($"{usings}\n{statements}\n{types}", parse, "Program.cs");
        CSharpCompilation compilation = CSharpCompilation.Create("Page" + Guid.NewGuid().ToString("N"), [program, CSharpSyntaxTree.ParseText(Template, parse, "Template.cs")], References,
            new CSharpCompilationOptions(OutputKind.ConsoleApplication, nullableContextOptions: NullableContextOptions.Enable));
        using var image = new MemoryStream();
        Diagnostic[] errors = [.. compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)];
        Assert.True(errors.Length == 0, $"{page}: a reader who follows the page gets a program that does not build:\n  {string.Join("\n  ", errors.Select(error => error.ToString()))}\n\n{program}");

        image.Position = 0;
        return new AssemblyLoadContext(page, isCollectible: false).LoadFromStream(image);
    }

    // The console template's implicit usings; ACME-FAN-MIB's class, which the reader's build generates into Fathom.Mibs and
    // the samples declare; and a Console of the program's own, so two programs in one process keep their output apart.
    private const string Template = """
        global using System;
        global using System.Collections.Generic;
        global using System.IO;
        global using System.Linq;
        global using System.Net.Http;
        global using System.Threading;
        global using System.Threading.Tasks;
        global using AcmeFanMib = Snippets.Reference.AcmeFanMib;
        global using Console = PageConsole;

        public static class PageConsole
        {
            public static readonly System.Text.StringBuilder Printed = new();
            public static void WriteLine(object? value) => Printed.Append(value).Append('\n');
        }
        """;

    private static IReadOnlyList<MetadataReference> References { get; } =
        [.. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).Select(path => MetadataReference.CreateFromFile(path))];

    private static string Text(string page) => File.ReadAllText(Path.Combine(Repository.Root, "docfx", page)).ReplaceLineEndings("\n");

    private static IReadOnlyList<Block> Blocks(string page)
        => [.. Marked().Matches(Text(page)).Select(match => new Block(match.Groups["name"].Value, match.Groups["code"].Value))];

    private sealed record Block(string Name, string Code);

    [GeneratedRegex(@"<!-- snippet: (?<name>[a-z0-9-]+) -->\n```csharp\n(?<code>(?:(?!```).*\n)*?)```", RegexOptions.Multiline)]
    private static partial Regex Marked();

    [GeneratedRegex(@"<!-- file: appsettings\.json -->\n```json\n(?<json>.*?)\n```", RegexOptions.Singleline)]
    private static partial Regex AppSettings();

    [GeneratedRegex(@"Output:\n\n```text\n(?<text>(?:(?!```).*\n)*?)```", RegexOptions.Multiline)]
    private static partial Regex Output();
}
