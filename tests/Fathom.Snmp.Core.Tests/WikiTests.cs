// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Text.RegularExpressions;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>The wiki is written in <c>wiki/</c> and published from it</b> (<c>.github/workflows/wiki.yml</c>), so the
/// checks a wiki cannot run on itself run here, before it is published: every <c>[[Page]]</c> link names a page that
/// exists, every page is reachable from the sidebar, and no page links to the maintainers' internal notes.
/// </summary>
/// <remarks>
/// A GitHub wiki page is its file name with hyphens for spaces: <c>[[Coming from Net-SNMP]]</c> is
/// <c>Coming-from-Net-SNMP.md</c>. Files that start with an underscore (<c>_Sidebar.md</c>, <c>_Footer.md</c>) are
/// the wiki's chrome, not pages.
/// </remarks>
public sealed partial class WikiTests
{
    private static string Wiki => Path.Combine(Repository.Root, "wiki");

    private static IReadOnlySet<string> Pages => Directory.EnumerateFiles(Wiki, "*.md")
        .Select(Path.GetFileNameWithoutExtension)
        .OfType<string>()
        .Where(name => !name.StartsWith('_'))
        .ToHashSet(StringComparer.Ordinal);

    private static IEnumerable<(string File, string Text)> Files => Directory.EnumerateFiles(Wiki, "*.md")
        .Select(path => (Path.GetFileName(path), File.ReadAllText(path)));

    private static string PageOf(string link) => link.Split('|')[^1].Trim().Replace(' ', '-');

    [Fact]
    public void Every_wiki_link_names_a_page()
    {
        IReadOnlySet<string> pages = Pages;
        string[] broken = [.. Files.SelectMany(file => WikiLink().Matches(file.Text)
            .Select(match => PageOf(match.Groups["page"].Value))
            .Where(page => !pages.Contains(page))
            .Select(page => $"{file.File} -> [[{page}]]"))];

        Assert.True(broken.Length == 0, "wiki links to pages that do not exist:\n  " + string.Join("\n  ", broken));
    }

    [Fact]
    public void Every_wiki_page_is_on_the_sidebar()
    {
        string sidebar = File.ReadAllText(Path.Combine(Wiki, "_Sidebar.md"));
        IReadOnlySet<string> linked = WikiLink().Matches(sidebar).Select(match => PageOf(match.Groups["page"].Value)).ToHashSet(StringComparer.Ordinal);
        string[] missing = [.. Pages.Where(page => !linked.Contains(page)).Order(StringComparer.Ordinal)];

        Assert.True(missing.Length == 0, "wiki pages the sidebar does not list:\n  " + string.Join("\n  ", missing));
    }

    [Fact]
    public void No_wiki_page_links_to_the_internal_design_notes()
    {
        string[] leaks = [.. Files.Where(file => DesignLink().IsMatch(file.Text)).Select(file => file.File)];

        Assert.True(leaks.Length == 0, "design/ holds the maintainers' internal notes and is never linked from the wiki:\n  " + string.Join("\n  ", leaks));
    }

    [GeneratedRegex(@"\[\[(?<page>[^\]]+)\]\]")]
    private static partial Regex WikiLink();

    [GeneratedRegex(@"(\]\(|/blob/[^/]+/|/tree/[^/]+/)design/")]
    private static partial Regex DesignLink();
}
