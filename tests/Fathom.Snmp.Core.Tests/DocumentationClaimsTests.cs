// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Text.RegularExpressions;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A claim that names its evidence can be checked, so the build checks it.</b>
/// `docs/RFC-CONFORMANCE.md` asserted eight agent behaviours the code does not have, each marked verified,
/// and cited two tests that do not exist. Prose cannot be validated mechanically — but the two things a
/// claim points *at* can: the test it names, and the source line it cites.
/// <para>
/// This is the same mechanism <c>DesignConformanceTests</c> uses for the event-id catalogue, applied to the
/// other direction. It deliberately checks only <b>claims of verification</b> — "verified by", "pinned by",
/// "tested by", "covered by" — because a plan that proposes a test to write is not making a false statement
/// by naming one that does not exist yet. Conflating the two inflates the problem by a factor of twenty:
/// across the documentation there are 369 test-shaped names, and only nine of them are claims.
/// </para>
/// <para>
/// The prose claims this cannot reach — "the size budget is enforced everywhere" — are answered instead by
/// pinning the behaviour they describe. That is what the failing tests in this suite are for.
/// </para>
/// </summary>
public class DocumentationClaimsTests
{
    private static DirectoryInfo Root()
    {
        var here = new DirectoryInfo(AppContext.BaseDirectory);
        while (here is not null && !Directory.Exists(Path.Combine(here.FullName, "docs"))) here = here.Parent;
        return here ?? throw new InvalidOperationException("no repository root above " + AppContext.BaseDirectory);
    }

    private static IEnumerable<FileInfo> CurrentDocs()
    {
        DirectoryInfo root = Root();
        foreach (string folder in (string[])["docs", "docfx"])
        {
            string path = Path.Combine(root.FullName, folder);
            if (!Directory.Exists(path)) continue;
            foreach (FileInfo file in new DirectoryInfo(path).EnumerateFiles("*.md", SearchOption.AllDirectories))
            {
                // _site is generated output; anything under an archive folder is deliberately historical.
                if (file.FullName.Contains("_site", StringComparison.Ordinal)) continue;
                if (file.FullName.Contains("archive", StringComparison.OrdinalIgnoreCase)) continue;
                yield return file;
            }
        }
    }

    private static string TestSource()
    {
        string tests = Path.Combine(Root().FullName, "tests");
        return string.Join('\n', new DirectoryInfo(tests)
            .EnumerateFiles("*.cs", SearchOption.AllDirectories)
            .Where(f => !f.FullName.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                     && !f.FullName.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(f => File.ReadAllText(f.FullName)));
    }

    /// <summary>"verified by X", "pinned by X", and their siblings, where X looks like a test method.</summary>
    private static readonly Regex Claim = new(
        @"(?:[Vv]erified(?: by|:)|[Pp]inned by|[Tt]ested by|[Pp]roven by|[Cc]overed by)[^.\n]{0,120}?`([A-Za-z][A-Za-z0-9]*(?:Tests)?\.?[A-Za-z_][A-Za-z0-9_]{6,})`",
        RegexOptions.Compiled, TimeSpan.FromSeconds(5));

    /// <summary>
    /// A document that says a test verifies something must name a test that exists. This is the exact failure
    /// that let the conformance page claim a size budget nothing enforced: the two tests it cited as evidence
    /// had never been written, and nothing in the build noticed.
    /// </summary>
    [Fact]
    public void Every_test_a_document_claims_as_evidence_exists()
    {
        string source = TestSource();
        List<string> broken = [];

        foreach (FileInfo doc in CurrentDocs())
        {
            foreach (Match m in Claim.Matches(File.ReadAllText(doc.FullName)))
            {
                string cited = m.Groups[1].Value;
                string method = cited.Split('.')[^1];
                if (method.EndsWith("Tests", StringComparison.Ordinal) || cited.Contains(".cs", StringComparison.Ordinal)) continue;
                if (!source.Contains(method + "(", StringComparison.Ordinal)) broken.Add($"{doc.Name}: {cited}");
            }
        }

        Assert.True(broken.Count == 0,
            "documentation claims a test as evidence that does not exist:\n  " + string.Join("\n  ", broken));
    }

    /// <summary>
    /// A document that cites a source location must cite one that is there. A reference that has drifted past
    /// the end of its file is how a reader learns the page was written against different code.
    /// </summary>
    [Fact]
    public void Every_source_location_a_document_cites_resolves()
    {
        var reference = new Regex(@"`((?:src|tests)/[A-Za-z0-9_./-]+\.cs):(\d+)", RegexOptions.Compiled, TimeSpan.FromSeconds(5));
        DirectoryInfo root = Root();
        List<string> broken = [];

        foreach (FileInfo doc in CurrentDocs())
        {
            foreach (Match m in reference.Matches(File.ReadAllText(doc.FullName)))
            {
                string path = Path.Combine(root.FullName, m.Groups[1].Value.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(path)) { broken.Add($"{doc.Name}: {m.Groups[1].Value} does not exist"); continue; }
                int lines = File.ReadAllLines(path).Length;
                if (int.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture) > lines)
                    broken.Add($"{doc.Name}: {m.Groups[1].Value}:{m.Groups[2].Value} past end of file ({lines} lines)");
            }
        }

        Assert.True(broken.Count == 0,
            "documentation cites a source location that is not there:\n  " + string.Join("\n  ", broken));
    }
}
