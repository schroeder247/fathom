// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A learning path is links, so its links are checked.</b> The pages under <c>docfx/articles/learn/</c> teach
/// nothing twice: each level sends the reader to a section of a tutorial, a how-to guide, a PowerShell step or a
/// help topic, by its heading. A renamed heading would leave a path pointing at nothing, and nothing else in the build
/// resolves a link (docs/DOCS-PLAN.md §7), so this does, for these pages.
/// <para>
/// The administrators' paths make one more promise: a reader who scripts in PowerShell or works at a terminal is never
/// sent to C#. A page they link to has no C# fence, apart from the configuration reference, which opens on the YAML and
/// keeps its C# in tabs (docs/DOCS-PLAN.md §8).
/// </para>
/// </summary>
public class LearningPathTests
{
    private static readonly Regex Link = new(@"\]\((?<target>[^)\s]+)\)", RegexOptions.Compiled, TimeSpan.FromSeconds(5));
    private static readonly Regex Heading = new(@"^#{1,6}\s+(?<text>.+?)\s*#*\s*$", RegexOptions.Compiled, TimeSpan.FromSeconds(5));

    /// <summary>The pages an administrator's path may link to although they hold C#: each opens on what the administrator reads.</summary>
    private static readonly string[] AdministratorExceptions = ["docfx/articles/reference/config-file.md"];

    private static DirectoryInfo Root()
    {
        var here = new DirectoryInfo(AppContext.BaseDirectory);
        while (here is not null && !Directory.Exists(Path.Combine(here.FullName, "docfx"))) here = here.Parent;
        return here ?? throw new InvalidOperationException("no repository root above " + AppContext.BaseDirectory);
    }

    private static IEnumerable<FileInfo> Paths() =>
        new DirectoryInfo(Path.Combine(Root().FullName, "docfx", "articles", "learn")).EnumerateFiles("*.md");

    /// <summary>A page's links that stay in the repository: (the file, the anchor or null), the file resolved against the page's folder.</summary>
    private static IEnumerable<(string Text, string File, string? Anchor)> LocalLinks(FileInfo page)
    {
        foreach (Match match in Link.Matches(Prose(File.ReadAllText(page.FullName))))
        {
            string target = match.Groups["target"].Value;
            if (target.Contains("://", StringComparison.Ordinal) || target.StartsWith("mailto:", StringComparison.Ordinal)) continue;
            int hash = target.IndexOf('#', StringComparison.Ordinal);
            string file = hash < 0 ? target : target[..hash];
            string? anchor = hash < 0 ? null : target[(hash + 1)..];
            if (anchor is not null && anchor.StartsWith("tab/", StringComparison.Ordinal)) continue;   // a DocFX tab, not a link
            string resolved = file.Length == 0 ? page.FullName : Path.GetFullPath(Path.Combine(page.DirectoryName!, file));
            yield return (target, resolved, anchor);
        }
    }

    /// <summary>The page without its fenced blocks: a <c># comment</c> in a shell fence is not a heading, and a link in code is not a link.</summary>
    private static string Prose(string markdown)
    {
        var prose = new StringBuilder();
        bool fenced = false;
        foreach (string line in markdown.ReplaceLineEndings("\n").Split('\n'))
        {
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal)) { fenced = !fenced; continue; }
            if (!fenced) prose.Append(line).Append('\n');
        }
        return prose.ToString();
    }

    /// <summary>The anchors a page's headings get, as GitHub and DocFX's modern template make them, a repeated heading numbered.</summary>
    private static HashSet<string> Anchors(string file)
    {
        HashSet<string> anchors = [];
        Dictionary<string, int> seen = [];
        foreach (string line in Prose(File.ReadAllText(file)).Split('\n'))
        {
            Match heading = Heading.Match(line);
            if (!heading.Success) continue;
            string slug = Slug(heading.Groups["text"].Value);
            int count = seen.GetValueOrDefault(slug);
            seen[slug] = count + 1;
            anchors.Add(count == 0 ? slug : $"{slug}-{count.ToString(CultureInfo.InvariantCulture)}");
        }
        return anchors;
    }

    private static string Slug(string heading)
    {
        var slug = new StringBuilder();
        foreach (char c in heading.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(c) || c is '-' or '_') slug.Append(c);
            else if (c == ' ') slug.Append('-');
        }
        return slug.ToString();
    }

    /// <summary>
    /// Every link on a learning path names a page that exists, and a heading that page has. A path that sends a reader
    /// to a section that was renamed fails here, not in front of the reader.
    /// </summary>
    [Fact]
    public void Every_link_on_a_learning_path_names_a_page_and_a_heading_that_exist()
    {
        List<string> broken = [];
        foreach (FileInfo page in Paths())
        {
            foreach ((string text, string file, string? anchor) in LocalLinks(page))
            {
                if (!File.Exists(file)) { broken.Add($"{page.Name}: ({text}) names no file"); continue; }
                if (anchor is not null && !Anchors(file).Contains(anchor)) broken.Add($"{page.Name}: ({text}) names no heading of {Path.GetFileName(file)}");
            }
        }
        Assert.True(broken.Count == 0, "learning-path links that lead nowhere:\n" + string.Join('\n', broken));
    }

    /// <summary>
    /// The PowerShell path and the CLI path send no one to C#: every page they link to holds no C# fence, apart from the
    /// pages <see cref="AdministratorExceptions"/> names.
    /// </summary>
    [Fact]
    public void The_administrators_paths_send_no_one_to_CSharp()
    {
        string root = Root().FullName;
        List<string> broken = [];
        foreach (string name in (string[])["powershell.md", "cli.md"])
        {
            var page = new FileInfo(Path.Combine(root, "docfx", "articles", "learn", name));
            foreach (string file in LocalLinks(page).Select(link => link.File).Where(File.Exists).Distinct())
            {
                string relative = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (AdministratorExceptions.Contains(relative)) continue;
                if (File.ReadAllText(file).Contains("```csharp", StringComparison.Ordinal)) broken.Add($"{name} links to {relative}, which holds C#");
            }
        }
        Assert.True(broken.Count == 0, "an administrator's path that sends its reader to C#:\n" + string.Join('\n', broken));
    }
}
