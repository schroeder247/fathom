// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Reflection;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>What a node remembers of how it was composed holds no secret, and costs the same whatever the configuration.</b>
/// The key that decides whether a target's node can be kept across a reload was the configuration's text: every
/// target's row, its reach words and the whole Security, Policies and Watches sections, serialized raw. So every node
/// held the community and every user's passphrases in clear for its life, and an estate of twenty thousand targets
/// held twenty thousand copies of the sections.
/// </summary>
public sealed class CompositionKeyTests
{
    private const string Community = "community-in-clear-1";
    private const string Passphrase = "passphrase-in-clear-1";

    private static IEnumerable<string> Keys(FathomContext context)
        => context.Environments.Targets.Select(node =>
            (string)node.GetType().GetProperty("CompositionKey", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(node)!);

    [Fact]
    public void A_nodes_composition_key_holds_no_secret_and_is_bounded()
    {
        FathomConfiguration configuration = new FathomConfiguration()
            .AddUser("ops", AuthProtocol.HmacSha256, Passphrase, PrivProtocol.Aes128, Passphrase)
            .Environment("lab", lab => lab.WithCommunity(Community)
                .Target("core-1", "127.0.0.1:1161")
                .Target("core-2", "127.0.0.1:1162", t => { t.Version = SnmpVersion.V3; t.User = "ops"; }));
        using FathomContext context = FathomContext.From(configuration);

        string[] keys = [.. Keys(context)];

        Assert.Equal(2, keys.Length);
        Assert.All(keys, key =>
        {
            Assert.DoesNotContain(Community, key, StringComparison.Ordinal);
            Assert.DoesNotContain(Passphrase, key, StringComparison.Ordinal);
            Assert.InRange(key.Length, 1, 128);
        });
    }

    /// <summary>The key still tells a changed target from an unchanged one: that is what it is for.</summary>
    [Fact]
    public void A_target_whose_words_change_composes_afresh_and_one_that_did_not_is_kept()
    {
        FathomConfiguration configuration = new FathomConfiguration()
            .Environment("lab", lab => lab.WithCommunity(Community).Target("core-1", "127.0.0.1:1161").Target("core-2", "127.0.0.1:1162"));
        using FathomContext context = FathomContext.From(configuration);
        IFathomTargetNode before1 = context.Environments.Targets["core-1"], before2 = context.Environments.Targets["core-2"];

        context.Environments.Reconcile(new FathomConfiguration()
            .Environment("lab", lab => lab.WithCommunity(Community).Target("core-1", "127.0.0.1:1161").Target("core-2", "127.0.0.1:1162", t => t.WithCommunity("another-one"))));

        Assert.Same(before1, context.Environments.Targets["core-1"]);
        Assert.NotSame(before2, context.Environments.Targets["core-2"]);
    }
}
