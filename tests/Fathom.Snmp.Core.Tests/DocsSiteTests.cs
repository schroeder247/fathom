// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Text.RegularExpressions;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>What a reader can follow, checked before it is published.</b> The snippet tests hold what a page's code says; these
/// hold the prose around it, which nothing compiled: every relative link and anchor lands, every page is on the
/// navigation and the navigation names only pages, a heading is linkable, a count written in words is not a count
/// somebody has to remember to change, a code block is either tested or says why it is not, and a word the SDK retired
/// stays retired.
/// </summary>
/// <remarks>
/// Each check here was a defect the 2026-12-21 documentation review found by hand on <c>main</c>: a cookbook anchor to
/// a renamed recipe, two <c>## Targets</c> headings on one page, four different cmdlet counts, an example that could not
/// bind. Anchors follow DocFX's (Markdig's GitHub-style) rule: lower case, punctuation dropped, spaces as hyphens.
/// </remarks>
public sealed partial class DocsSiteTests
{
    private static string Site => Path.Combine(Repository.Root, "docfx");

    private static string Relative(string path) => Path.GetRelativePath(Repository.Root, path).Replace('\\', '/');

    /// <summary>The pages a reader is sent to: the site's own, the README and the repository's <c>docs/</c>.</summary>
    private static IEnumerable<string> Pages() =>
        Directory.EnumerateFiles(Path.Combine(Site, "articles"), "*.md", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(Path.Combine(Site, "powershell"), "*.md"))
            .Concat(Directory.EnumerateFiles(Path.Combine(Site, "api"), "*.md"))
            .Concat(Directory.EnumerateFiles(Path.Combine(Repository.Root, "docs"), "*.md"))
            .Append(Path.Combine(Site, "index.md"))
            .Append(Path.Combine(Repository.Root, "README.md"))
            .Append(Path.Combine(Repository.Root, "TROUBLESHOOTING.md"));

    /// <summary>A page without its code: a link or a heading inside a fence is an example of one, not one.</summary>
    private static string Prose(string path) => InlineCode().Replace(Fence().Replace(File.ReadAllText(path), "\n"), "`…`");

    private static string Slug(string heading)
    {
        string text = MarkdownLink().Replace(heading, "${text}").Trim().ToLowerInvariant();
        return string.Concat(text.Where(character => char.IsLetterOrDigit(character) || character is ' ' or '-' or '_')).Replace(' ', '-');
    }

    private static HashSet<string> Anchors(string path)
    {
        string page = Fence().Replace(File.ReadAllText(path), "\n");
        HashSet<string> anchors = new(StringComparer.Ordinal);
        foreach (Match heading in Heading().Matches(page))
        {
            string slug = Slug(heading.Groups["text"].Value);
            // A second heading of the same words is the first's anchor with a number after it.
            for (int repeat = 1; !anchors.Add(repeat == 1 ? slug : $"{slug}-{repeat - 1}"); repeat++) { }
        }

        anchors.UnionWith(ExplicitAnchor().Matches(page).Select(match => match.Groups["id"].Value));
        return anchors;
    }

    [Fact]
    public void Every_relative_link_and_anchor_lands()
    {
        Dictionary<string, HashSet<string>> anchors = new(StringComparer.Ordinal);
        List<string> broken = [];
        foreach (string page in Pages())
        {
            foreach (Match link in RelativeLink().Matches(Prose(page)))
            {
                string file = Uri.UnescapeDataString(link.Groups["file"].Value);
                string anchor = link.Groups["anchor"].Value;
                string target = file.Length == 0 ? page : Path.GetFullPath(Path.Combine(Path.GetDirectoryName(page)!, file));
                if (!File.Exists(target) && !Directory.Exists(target))
                {
                    broken.Add($"{Relative(page)} -> {file} (no such file)");
                }
                // #tab/name is a DocFX tab's title, not a place on the page.
                else if (anchor.Length > 0 && !anchor.StartsWith("tab/", StringComparison.Ordinal) && target.EndsWith(".md", StringComparison.Ordinal))
                {
                    if (!anchors.TryGetValue(target, out HashSet<string>? known)) anchors[target] = known = Anchors(target);
                    if (!known.Contains(anchor)) broken.Add($"{Relative(page)} -> {file}#{anchor} (no such heading)");
                }
            }
        }

        Assert.True(broken.Count == 0, "links a reader cannot follow:\n  " + string.Join("\n  ", broken));
    }

    [Fact]
    public void The_navigation_names_every_page_and_only_pages()
    {
        List<string> wrong = [];
        foreach (string folder in (string[])["articles", "powershell"])
        {
            string root = Path.Combine(Site, folder);
            HashSet<string> named = TocEntry().Matches(File.ReadAllText(Path.Combine(root, "toc.yml")))
                .Select(match => match.Groups["href"].Value)
                .Where(href => href.EndsWith(".md", StringComparison.Ordinal))
                .ToHashSet(StringComparer.Ordinal);
            wrong.AddRange(named.Where(href => !File.Exists(Path.Combine(root, href))).Select(href => $"{folder}/toc.yml names {href}, which does not exist"));
            wrong.AddRange(Directory.EnumerateFiles(root, "*.md", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
                .Where(page => !named.Contains(page))
                .Select(page => $"{folder}/{page} is on no navigation"));
        }

        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }

    [Fact]
    public void No_article_has_two_sections_of_one_name()
    {
        string[] twice = [.. Directory.EnumerateFiles(Path.Combine(Site, "articles"), "*.md", SearchOption.AllDirectories)
            .SelectMany(page => SecondLevelHeading().Matches(Fence().Replace(File.ReadAllText(page), "\n"))
                .GroupBy(heading => Slug(heading.Groups["text"].Value), StringComparer.Ordinal)
                .Where(group => group.Count() > 1)
                .Select(group => $"{Relative(page)}: ## {group.First().Groups["text"].Value.Trim()}"))];

        Assert.True(twice.Length == 0, "a second section of the same name cannot be linked to:\n  " + string.Join("\n  ", twice));
    }

    [Fact]
    public void The_module_page_lists_the_cmdlets_the_manifest_exports()
    {
        string manifest = File.ReadAllText(Path.Combine(Repository.Root, "src", "Fathom.Snmp.PowerShell", "Fathom.Snmp.psd1"));
        string exported = manifest[manifest.IndexOf("CmdletsToExport", StringComparison.Ordinal)..];
        string[] cmdlets = [.. CmdletName().Matches(exported[..exported.IndexOf(')')]).Select(match => match.Value).Order(StringComparer.Ordinal)];
        string[] listed = [.. ModulePageEntry().Matches(File.ReadAllText(Path.Combine(Site, "powershell", "Fathom.md")))
            .Select(match => match.Groups["name"].Value).Order(StringComparer.Ordinal)];

        Assert.NotEmpty(cmdlets);
        Assert.Equal(cmdlets, listed);
    }

    [Fact]
    public void No_page_counts_the_cmdlets_in_words()
    {
        // The count is the manifest's and changes with it: four pages each carried a different one.
        string[] counted = [.. Pages()
            .Concat(Directory.EnumerateFiles(Path.Combine(Repository.Root, "wiki"), "*.md"))
            .Append(Path.Combine(Repository.Root, "src", "Fathom.Snmp.PowerShell", "en-US", "about_Fathom.help.txt"))
            .SelectMany(page => CountedCmdlets().Matches(File.ReadAllText(page)).Select(match => $"{Relative(page)}: \"{match.Value}\""))];

        Assert.True(counted.Length == 0, "a cmdlet count written into prose goes stale:\n  " + string.Join("\n  ", counted));
    }

    [Fact]
    public void Every_code_block_is_tested_or_says_why_it_is_not()
    {
        const string examples = "<!-- examples: run against samples/Lab by DocumentationExampleTests -->";
        List<string> unguarded = [];
        foreach (string page in Directory.EnumerateFiles(Path.Combine(Site, "articles"), "*.md", SearchOption.AllDirectories))
        {
            string text = File.ReadAllText(page).ReplaceLineEndings("\n");
            bool run = text.Contains(examples, StringComparison.Ordinal);
            foreach (Match fence in OpeningFence().Matches(text))
            {
                string language = fence.Groups["language"].Value;
                string above = fence.Groups["above"].Value;
                bool guarded = language switch
                {
                    "csharp" => above.StartsWith("<!-- snippet: ", StringComparison.Ordinal) || above.StartsWith("<!-- illustrative: ", StringComparison.Ordinal),
                    "powershell" => run || above.StartsWith("<!-- not run: ", StringComparison.Ordinal),
                    _ => true,
                };
                if (!guarded) unguarded.Add($"{Relative(page)}:{text[..fence.Index].Count(character => character == '\n') + 2} ({language})");
            }
        }

        Assert.True(unguarded.Count == 0,
            "a C# block is a region (<!-- snippet: name -->) or says <!-- illustrative: why -->; a PowerShell block is on a page the lab runs or says <!-- not run: why -->:\n  "
            + string.Join("\n  ", unguarded));
    }

    [Theory]
    [InlineData("`Fathom:` drive")]
    [InlineData("-FathomConfiguration")]
    [InlineData("-FathomContext")]
    [InlineData("FathomContext")]
    [InlineData("channel profile")]
    [InlineData("explore-the-drive")]
    [InlineData("OidPrefix")]
    public void A_retired_word_stays_retired(string word)
    {
        // The changelog and the wiki's Releases page are history, and may say what a thing was called.
        string[] pages = [.. Pages()
            .Concat(Directory.EnumerateFiles(Path.Combine(Repository.Root, "wiki"), "*.md").Where(page => Path.GetFileName(page) != "Releases.md"))
            .Where(page => File.ReadAllText(page).Contains(word, StringComparison.OrdinalIgnoreCase))
            .Select(Relative)];

        Assert.True(pages.Length == 0, $"\"{word}\" was removed from the SDK and is still taught in:\n  " + string.Join("\n  ", pages));
    }

    [Fact]
    public void Every_link_to_the_published_site_names_a_page_it_is_built_from()
    {
        string[] broken = [.. Directory.EnumerateFiles(Path.Combine(Repository.Root, "wiki"), "*.md")
            .Append(Path.Combine(Repository.Root, "README.md"))
            .Append(Path.Combine(Repository.Root, "TROUBLESHOOTING.md"))
            .SelectMany(page => SiteLink().Matches(File.ReadAllText(page))
                .Select(match => match.Groups["path"].Value)
                .Where(path => !File.Exists(Path.Combine(Site, path + ".md")))
                .Select(path => $"{Relative(page)} -> {path}.html"))];

        Assert.True(broken.Length == 0, "links to site pages that no source builds:\n  " + string.Join("\n  ", broken));
    }

    [Fact]
    public void The_module_is_the_version_the_build_stamps()
    {
        string props = File.ReadAllText(Path.Combine(Repository.Root, "Directory.Build.props"));
        string manifest = File.ReadAllText(Path.Combine(Repository.Root, "src", "Fathom.Snmp.PowerShell", "Fathom.Snmp.psd1"));
        string suffix = VersionSuffix().Match(props).Groups["suffix"].Value;

        Assert.NotEmpty(suffix);
        // PowerShell's prerelease label takes no dot: alpha.6 is alpha6 there.
        Assert.Equal(suffix.Replace(".", "", StringComparison.Ordinal), Prerelease().Match(manifest).Groups["label"].Value);
    }

    [GeneratedRegex(@"^(?<mark>```+|~~~+)[^\n]*\n.*?^\k<mark>[ \t]*$", RegexOptions.Multiline | RegexOptions.Singleline)]
    private static partial Regex Fence();

    [GeneratedRegex(@"`[^`\n]+`")]
    private static partial Regex InlineCode();

    [GeneratedRegex(@"\[(?<text>[^\]]*)\]\([^)]*\)")]
    private static partial Regex MarkdownLink();

    [GeneratedRegex(@"^#{1,6}[ \t]+(?<text>.+?)[ \t]*#*[ \t]*$", RegexOptions.Multiline)]
    private static partial Regex Heading();

    [GeneratedRegex(@"^##[ \t]+(?<text>.+?)[ \t]*$", RegexOptions.Multiline)]
    private static partial Regex SecondLevelHeading();

    [GeneratedRegex(@"<a\s+(?:id|name)=""(?<id>[^""]+)""")]
    private static partial Regex ExplicitAnchor();

    [GeneratedRegex(@"\]\((?![a-z][a-z0-9+.-]*:|//)(?<file>[^)\s#]*)(?:#(?<anchor>[^)\s]*))?(?:\s+""[^""]*"")?\)")]
    private static partial Regex RelativeLink();

    [GeneratedRegex(@"^\s*(?:-\s+)?href:\s*(?<href>\S+)\s*$", RegexOptions.Multiline)]
    private static partial Regex TocEntry();

    [GeneratedRegex(@"[A-Z][A-Za-z]+-[A-Za-z]+")]
    private static partial Regex CmdletName();

    [GeneratedRegex(@"^### \[(?<name>[A-Z][A-Za-z]+-[A-Za-z]+)\]", RegexOptions.Multiline)]
    private static partial Regex ModulePageEntry();

    [GeneratedRegex(@"\b(?:\d+|(?:twenty|thirty|forty|fifty|sixty|seventy|eighty|ninety)(?:-[a-z]+)?)\s+cmdlets\b", RegexOptions.IgnoreCase)]
    private static partial Regex CountedCmdlets();

    [GeneratedRegex(@"(?<=\n)(?<above>[^\n]*)\n```(?<language>[a-z]+)[ \t]*\n")]
    private static partial Regex OpeningFence();

    [GeneratedRegex(@"schroeder247\.github\.io/fathom/(?<path>[A-Za-z0-9_./-]+?)\.html")]
    private static partial Regex SiteLink();

    [GeneratedRegex(@"<VersionSuffix>(?<suffix>[^<]+)</VersionSuffix>")]
    private static partial Regex VersionSuffix();

    [GeneratedRegex(@"Prerelease\s*=\s*'(?<label>[^']+)'")]
    private static partial Regex Prerelease();
}
