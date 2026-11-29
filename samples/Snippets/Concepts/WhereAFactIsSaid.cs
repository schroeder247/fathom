// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
namespace Fathom.Samples.Snippets.Concepts;

// docfx/articles/concepts/where-a-fact-is-said.md: the tree gives reach, a watch gives the ask, a policy enforces.
internal static class WhereAFactIsSaid
{
    public static async Task<int> TopologyAsync(SnmpEnvironments root, SnmpEnvironment acme)
    {
        #region where-a-fact-is-said-topology
        IReadOnlyList<SnmpNeighbor> heard = await acme.Targets["core-1"].NeighborsAsync();   // who is on each port, and how they are reached
        IReadOnlyList<SnmpLink> links = await acme.LinksAsync();                             // every device's neighbours, joined to the devices of the scope
        int devices = await root.ExploreAsync(hops: 2);                                      // follow the cables: neighbours become targets
        #endregion
        return devices;
    }
}
