// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>The tree is a path: environment, then site, then target.</b> Each level's indexer takes the names
/// directly beneath it — <c>Environments["lab"]["dallas"]["core-1"]</c> — and <c>Targets["core-1"]</c> is the
/// one way to reach a target wherever it sits.
/// </summary>
public sealed class PathTests
{
    private static FathomContext Context() => FathomContext.From(new FathomConfiguration()
        .Environment("lab", lab => lab
            .Scope("dallas", dallas => dallas.Target("core-1", "10.0.0.1").Target("core-2", "10.0.0.2"))
            .Target("stray-1", "10.0.0.9")));

    [Fact]
    public void Each_level_is_indexed_by_the_names_directly_beneath_it()
    {
        using FathomContext context = Context();

        FathomEnvironment lab = context.Environments["lab"];
        IFathomScope dallas = lab["dallas"];
        IFathomTargetNode core1 = dallas["core-1"];

        Assert.Equal("lab", lab.Name);
        Assert.Equal("dallas", dallas.Name);
        Assert.Equal("core-1", core1.Target.Name);
        Assert.Same(core1, context.Environments.Targets["core-1"]);                        // the same node either way
        Assert.Same(core1, lab.Targets["core-1"]);
        Assert.Equal(["core-1", "core-2", "stray-1"], lab.Targets.Select(node => node.Target.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Each_indexer_throws_and_has_a_soft_sibling()
    {
        using FathomContext context = Context();

        Assert.Throws<KeyNotFoundException>(() => context.Environments["prod"]);
        Assert.False(context.Environments.TryGetValue("prod", out _));
        Assert.True(context.Environments.TryGetValue("lab", out FathomEnvironment? lab));
        Assert.True(lab.TryGetValue("dallas", out _));
        Assert.False(lab.TryGetValue("houston", out _));
        Assert.False(context.Environments.Targets.TryGetValue("core-9", out _));
    }

    [Fact]
    public void Asking_an_environment_for_a_target_by_the_site_indexer_says_where_targets_are()
    {
        using FathomContext context = Context();

        KeyNotFoundException refused = Assert.Throws<KeyNotFoundException>(() => context.Environments["lab"]["core-1"]);

        Assert.Contains("Targets[\"core-1\"]", refused.Message, StringComparison.Ordinal);
        Assert.Contains("dallas", refused.Message, StringComparison.Ordinal);               // and which sites there are
    }
}
