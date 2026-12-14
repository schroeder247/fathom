// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Text.RegularExpressions;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A design document published on the site is rendered from the one in <c>docs/</c>, never kept beside it.</b> The
/// site's copy is the source with its licence header swapped for a marker, its links to other design documents
/// pointed where the site has them, and any passage marked <c>&lt;!-- repo only --&gt;…&lt;!-- /repo only --&gt;</c> left
/// out; this compares the copy with that rendering, so an edit to the source cannot leave the page behind.
/// </summary>
/// <remarks><c>FATHOM_WRITE_PAGES=1</c> renders the copies, as the other derived files are re-rendered.</remarks>
public sealed partial class MirroredPageTests
{
    // Each design document the site publishes, and where.
    private static readonly (string Source, string Page)[] Mirrors =
    [
        ("docs/COVERAGE.md", "docfx/articles/reference/coverage.md"),
        ("docs/RFC-CONFORMANCE.md", "docfx/articles/reference/rfc-conformance.md"),
    ];

    // Where a link from a design document to another lands on the site: the site's own page when it has one,
    // the repository otherwise.
    private static readonly Dictionary<string, string> Links = new(StringComparer.Ordinal)
    {
        ["FEATURES.md"] = "feature-catalog.md",
        ["COVERAGE.md"] = "coverage.md",
        ["RFC-CONFORMANCE.md"] = "rfc-conformance.md",
    };

    [Fact]
    public void Every_published_design_document_is_rendered_from_its_source()
    {
        bool write = Environment.GetEnvironmentVariable("FATHOM_WRITE_PAGES") == "1";
        var drifted = new List<string>();
        foreach ((string source, string page) in Mirrors)
        {
            string rendered = Render(source, File.ReadAllText(Path.Combine(Repository.Root, source)).ReplaceLineEndings("\n"));
            string path = Path.Combine(Repository.Root, page);
            if (write) File.WriteAllText(path, rendered);
            if (File.ReadAllText(path).ReplaceLineEndings("\n") != rendered) drifted.Add($"{page} (from {source})");
        }

        Assert.True(drifted.Count == 0, "pages that no longer render from their source; re-render with FATHOM_WRITE_PAGES=1:\n  " + string.Join("\n  ", drifted));
    }

    private static string Render(string source, string text)
    {
        text = Header().Replace(text, $"<!-- Generated from {source} by MirroredPageTests (FATHOM_WRITE_PAGES=1) — edit that file, not this one. -->\n", 1);
        text = RepoOnly().Replace(text, string.Empty);
        return Link().Replace(text, match =>
        {
            string target = match.Groups["target"].Value;
            if (target.StartsWith("../docfx/articles/reference/", StringComparison.Ordinal)) return $"]({target["../docfx/articles/reference/".Length..]})";
            if (Links.TryGetValue(target, out string? page)) return $"]({page})";
            return File.Exists(Path.Combine(Repository.Root, "docs", target))
                ? $"](https://github.com/schroeder247/fathom/blob/main/docs/{target})"
                : match.Value;
        });
    }

    [GeneratedRegex(@"\A<!--\n.*?-->\n", RegexOptions.Singleline)]
    private static partial Regex Header();

    [GeneratedRegex(@"<!-- repo only -->.*?<!-- /repo only -->", RegexOptions.Singleline)]
    private static partial Regex RepoOnly();

    [GeneratedRegex(@"\]\((?<target>[^)#:]+\.md)\)")]
    private static partial Regex Link();
}
