// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>Every expression the reference shows is one Fathom accepts.</b> <c>reference/expressions.md</c> lists target
/// expressions under <c>&lt;!-- expressions: target --&gt;</c> and sample expressions under
/// <c>&lt;!-- expressions: sample --&gt;</c>, one a line. Each is written where a reader would write it — a policy's
/// <c>When</c>, a watch rule's <c>When</c> — and bound through the configuration, whose validator compiles it, so a member
/// renamed in the code, or an example that never compiled, fails here rather than in a reader's file.
/// </summary>
public sealed partial class ExpressionReferenceTests
{
    private static string Page => Path.Combine(Repository.Root, "docfx", "articles", "reference", "expressions.md");

    public static TheoryData<string> TargetExpressions() => [.. Listed("target")];

    public static TheoryData<string> SampleExpressions() => [.. Listed("sample")];

    [Theory]
    [MemberData(nameof(TargetExpressions))]
    public void A_target_expression_the_reference_shows_compiles(string expression)
        => _ = Bound(new() { ["Policies:shown:When"] = expression, ["Policies:shown:Effect"] = "Audit", ["Policies:shown:Log:Message"] = "shown" });

    [Theory]
    [MemberData(nameof(SampleExpressions))]
    public void A_sample_expression_the_reference_shows_compiles(string expression)
        => _ = Bound(new() { ["Watches:shown:Objects:0"] = "sysName", ["Watches:shown:Rules:0:When"] = expression, ["Watches:shown:Rules:0:Message"] = "shown" });

    /// <summary>The same path refuses what does not compile, so the two theories above prove something.</summary>
    [Fact]
    public void A_misspelt_member_is_refused_on_either_side()
    {
        InvalidOperationException target = Assert.Throws<InvalidOperationException>(() => Bound(new() { ["Policies:p:When"] = "Adress == \"x\"", ["Policies:p:Effect"] = "Deny" }));
        Assert.Contains("Fathom:Policies:p:When", target.Message, StringComparison.Ordinal);

        InvalidOperationException sample = Assert.Throws<InvalidOperationException>(() => Bound(new() { ["Watches:w:Objects:0"] = "sysName", ["Watches:w:Rules:0:When"] = "Objct.Name == \"x\"" }));
        Assert.Contains("Fathom:Watches:w:Rules:0:When", sample.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_reference_lists_both_kinds()
    {
        Assert.NotEmpty(Listed("target"));
        Assert.NotEmpty(Listed("sample"));
    }

    private static FathomConfiguration Bound(Dictionary<string, string?> keys)
        => FathomConfiguration.Bind(new ConfigurationBuilder().AddInMemoryCollection(keys).Build());

    private static IEnumerable<string> Listed(string kind)
    {
        string text = File.ReadAllText(Page).ReplaceLineEndings("\n");
        Match list = new Regex($"<!-- expressions: {kind} -->\\n```text\\n(?<lines>(?:(?!```).*\\n)*?)```").Match(text);
        return list.Success ? list.Groups["lines"].Value.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : [];
    }
}
