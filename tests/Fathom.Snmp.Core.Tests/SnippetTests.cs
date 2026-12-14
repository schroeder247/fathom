// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A page's C# is a region of a program that builds</b> -- the Azure SDK's snippet convention, which the
/// documentation plan follows (docs/DOCS-PLAN.md §4). A fenced <c>csharp</c> block headed
/// <c>&lt;!-- snippet: read-one-value --&gt;</c> is the <c>#region read-one-value</c> of a program under
/// <c>samples/</c>, word for word: the build compiles the region, and this compares the page with it, so a renamed
/// member breaks the program and then the page, never the page alone.
/// </summary>
/// <remarks>
/// <c>FATHOM_WRITE_SNIPPETS=1</c> writes every marked fence from its region, as <c>FATHOM_DOCS_WRITE=1</c> refreshes the
/// PowerShell pages' output: a region is edited in the program, and the pages follow.
/// </remarks>
public sealed partial class SnippetTests
{
    private static string Docs => Path.Combine(Repository.Root, "docfx");

    private static string Samples => Path.Combine(Repository.Root, "samples");

    [Fact]
    public void Every_marked_fence_is_its_region_word_for_word()
    {
        IReadOnlyDictionary<string, string> regions = Regions();
        bool write = Environment.GetEnvironmentVariable("FATHOM_WRITE_SNIPPETS") == "1";
        var problems = new List<string>();

        foreach (string page in Pages())
        {
            string text = File.ReadAllText(page).ReplaceLineEndings("\n");
            string relative = Path.GetRelativePath(Repository.Root, page).Replace('\\', '/');
            string rewritten = Marked().Replace(text, match =>
            {
                string name = match.Groups["name"].Value;
                if (!regions.TryGetValue(name, out string? region))
                {
                    problems.Add($"{relative}: snippet '{name}' names no #region under samples/");
                    return match.Value;
                }

                if (match.Groups["code"].Value != region) problems.Add($"{relative}: snippet '{name}' differs from its region");
                return $"{match.Groups["head"].Value}{region}{match.Groups["tail"].Value}";
            });
            if (write && rewritten != text) File.WriteAllText(page, rewritten);
        }

        if (write) problems.RemoveAll(problem => problem.EndsWith("differs from its region", StringComparison.Ordinal));
        Assert.True(problems.Count == 0, "C# on the pages has drifted from the programs it is copied from; re-render with FATHOM_WRITE_SNIPPETS=1 and review the diff:\n  " + string.Join("\n  ", problems));
    }

    [Fact]
    public void Every_region_is_shown_on_some_page()
    {
        HashSet<string> shown = [.. Pages().SelectMany(page => Marked().Matches(File.ReadAllText(page).ReplaceLineEndings("\n")).Select(match => match.Groups["name"].Value))];

        string[] unused = [.. Regions().Keys.Where(name => !shown.Contains(name)).Order(StringComparer.Ordinal)];

        Assert.True(unused.Length == 0, "regions no page shows (a page's fence marked <!-- snippet: name -->): " + string.Join(", ", unused));
    }

    // Every #region under samples/, by name, its body dedented as a page shows it. Names are unique across the repository.
    private static IReadOnlyDictionary<string, string> Regions()
    {
        var regions = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string file in Directory.EnumerateFiles(Samples, "*.cs", SearchOption.AllDirectories).Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) && !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
        {
            string[] lines = File.ReadAllText(file).ReplaceLineEndings("\n").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                Match opened = RegionStart().Match(lines[i]);
                if (!opened.Success) continue;
                string name = opened.Groups["name"].Value;
                int end = Array.FindIndex(lines, i + 1, line => line.TrimStart().StartsWith("#endregion", StringComparison.Ordinal));
                Assert.True(end > i, $"{file}: #region {name} has no #endregion");
                Assert.False(regions.ContainsKey(name), $"#region {name} is declared twice; region names are unique across the repository");
                regions[name] = Dedent(lines[(i + 1)..end]);
                i = end;
            }
        }

        return regions;
    }

    // The documentation's pages, the repository's README, and the cookbook's README, which shows the same recipes where
    // GitHub shows the program.
    private static IEnumerable<string> Pages()
        => Directory.EnumerateFiles(Docs, "*.md", SearchOption.AllDirectories).Where(page => !page.Contains("_site", StringComparison.Ordinal))
            .Append(Path.Combine(Repository.Root, "README.md"))
            .Append(Path.Combine(Repository.Root, "samples", "Cookbook", "README.md"));

    private static string Dedent(string[] lines)
    {
        int indent = lines.Where(line => line.Trim().Length > 0).Select(line => line.Length - line.TrimStart().Length).DefaultIfEmpty(0).Min();
        var text = new StringBuilder();
        foreach (string line in lines) text.Append(line.Length >= indent ? line[indent..].TrimEnd() : line.TrimEnd()).Append('\n');
        return text.ToString();
    }

    [GeneratedRegex(@"^\s*#region\s+(?<name>[a-z0-9]+(?:-[a-z0-9]+)*)\s*$")]
    private static partial Regex RegionStart();

    // The marker, the fence's opening line, its code (every line up to the closing fence, each ending in a newline), and the closing fence.
    [GeneratedRegex(@"(?<head><!-- snippet: (?<name>[a-z0-9-]+) -->\n```csharp\n)(?<code>(?:(?!```).*\n)*?)(?<tail>```)", RegexOptions.Multiline)]
    private static partial Regex Marked();
}
