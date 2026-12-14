// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom;
using Fathom.Snmp;
namespace Snippets.Concepts;

// docfx/articles/concepts/where-a-fact-is-said.md: the tree gives reach, a watch gives the ask, a policy enforces.
internal static class WhereAFactIsSaid
{
    [ConfigurationExample("where-a-fact-is-said-tree")]
    public static FathomConfiguration Tree()
    {
        #region where-a-fact-is-said-tree
        FathomConfiguration configuration = new FathomConfiguration()
            .Environment("acme", acme => acme
                .WithTimeout(TimeSpan.FromSeconds(5))
                .Scope("hq", hq => hq
                    .WithCommunity("hq-ro")                    // everyone here answers to this ...
                    .WithTimeout(TimeSpan.FromSeconds(2))      // ... in two seconds
                    .Target("core-1", "10.40.1.1")
                    .Target("core-2", "10.40.1.2", core2 => core2.WithChannel(channel => channel.WithTimeout(TimeSpan.FromMilliseconds(500))))));
        #endregion
        return configuration;
    }

    [ConfigurationExample("where-a-fact-is-said-watches")]
    public static FathomConfiguration Watches()
    {
        #region where-a-fact-is-said-watches
        FathomConfiguration configuration = new FathomConfiguration()
            .Watch("system", system => system.WithInterval(TimeSpan.FromMinutes(5)).WithObjects("sysUpTime", "sysName"))   // assigned nowhere: everywhere
            .Watch("core-ifs", ifs => ifs.WithInterval(TimeSpan.FromSeconds(30)).WithObjects("ifTable").Where("Tag(\"role\") == \"core\""))
            .Watch("wan-traffic", wan => wan.WithInterval(TimeSpan.FromSeconds(10)).WithObjects("ifHCInOctets", "ifHCOutOctets"))
            .Environment("acme", acme => acme
                .Scope("hq", hq => hq.WithWatches("wan-traffic")));                                                         // assigned here, in the path
        #endregion
        return configuration;
    }

    [ConfigurationExample("where-a-fact-is-said-policies")]
    public static FathomConfiguration Policies()
    {
        #region where-a-fact-is-said-policies
        FathomConfiguration configuration = new FathomConfiguration()
            .AddUser("ops", AuthProtocol.HmacSha256, "auth-pass-1234", PrivProtocol.Aes128, "priv-pass-1234")
            .Policy("v3-for-core", policy => policy.Where("Tag(\"role\") == \"core\"").Modify(set => set.WithUser("ops")))
            .Policy("cisco-detail", policy => policy.Where("Tag(\"vendor\") == \"cisco\"").Append(add => add.WithWatches("cisco-cpu")))
            .Policy("no-v1", policy => policy.Where("Version == \"V1\"").Deny())
            .Environment("acme", acme => acme
                .Assign("no-v1")
                .Scope("hq", hq => hq
                    .Assign("v3-for-core")
                    .Target("lab-1", "10.40.9.1", lab1 => lab1.Exempt("no-v1"))));
        #endregion
        return configuration;
    }

    [ConfigurationExample("where-a-fact-is-said-identity")]
    public static FathomConfiguration Identity()
    {
        #region where-a-fact-is-said-identity
        FathomConfiguration configuration = new FathomConfiguration()
            .Policy("lldp-detail", policy => policy.Where("Implements(\"LLDP-MIB\")").Append(add => add.WithWatches("neighbours")))
            .Policy("cisco-memory", policy => policy.Where("Identity != null && Identity.Enterprise == 9").Append(add => add.WithWatches("cisco-memory")));
        #endregion
        return configuration;
    }

    public static async Task<int> TopologyAsync(FathomEnvironments root, FathomEnvironment acme)
    {
        #region where-a-fact-is-said-topology
        IReadOnlyList<SnmpNeighbor> heard = await acme.Targets["core-1"].NeighborsAsync();   // who is on each port, and how they are reached
        IReadOnlyList<SnmpRoutingNeighbor> routes = await acme.Targets["core-1"].RoutingNeighborsAsync();   // its OSPF neighbours, BGP peers, IS-IS adjacencies
        IReadOnlyList<SnmpLink> links = await acme.LinksAsync();                             // every device's neighbours, joined to the devices of the scope
        int devices = await root.ExploreAsync(hops: 2);                                      // follow the cables and the routing: neighbours become targets
        #endregion
        return devices;
    }
}
