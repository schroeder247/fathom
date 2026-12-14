// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.DependencyInjection;

namespace Fathom;

/// <summary>
/// <b>Who may read what, from the directory.</b> This is the one question about SNMP a directory genuinely
/// owns the answer to. A credential cannot be checked against LDAP — USM proves possession of a key against
/// this engine, and a community is checked against this engine's own copy — but <i>membership</i> is exactly
/// what a directory is for, and VACM is membership: a security name belongs to a group, and a group may read
/// a view (RFC 3415).
/// </summary>
/// <remarks>
/// A group entry named <c>fathom-vacm-readers</c> is the VACM group <c>readers</c>. Its own attributes say
/// what the group may see — <c>fathomView: system</c>, <c>fathomViewExclude: snmpCommunityTable</c>,
/// <c>fathomVacmWrite: TRUE</c> — and the communities that stand for it (<c>fathomCommunity</c>). A USM user
/// joins by being a member, the same back-link that assigns a watch to a device.
/// </remarks>
public static class LdapVacm
{
    /// <summary>Read the access control the directory describes.</summary>
    /// <param name="options">Where the directory is, and what its attributes mean.</param>
    /// <param name="mib">How a view's subtree names resolve; the standard corpus by default.</param>
    public static Vacm Read(LdapDirectoryOptions options, SnmpMib? mib = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        mib ??= SnmpMib.Default;
        LdapAttributeMap map = options.Attributes;

        using ILdapDirectory directory = options.Open();
        IReadOnlyList<LdapEntry> entries = directory.Search(options.BaseDn, options.Filter, LdapSearchScope.Subtree, map.Wanted());

        var vacm = new Vacm().ResolveSubtreesWith(name => mib.Resolve(name).Oid);
        foreach (LdapEntry group in entries.Where(entry => options.Groups.Means(entry.Rdn) is ("vacm", _)).OrderBy(entry => entry.Dn, StringComparer.OrdinalIgnoreCase))
        {
            string name = options.Groups.Means(group.Rdn)!.Value.Value;
            // One view per group, named for it: a second name for the same set of subtrees would be a second
            // thing to keep in step, and nothing here needs two groups to share one view.
            vacm.AddView(name, [.. group.Values(map.View).Select(SnmpObjectReference.FromString)]);
            if (group.Values(map.ViewExclude) is { Count: > 0 } excluded)
                vacm.Exclude(name, [.. excluded.Select(SnmpObjectReference.FromString)]);
            bool writes = string.Equals(group.Value(map.VacmWrite), "TRUE", StringComparison.OrdinalIgnoreCase);
            vacm.Grant(name, readView: name, writeView: writes ? name : null);
            foreach (string community in group.Values(map.Community)) vacm.AddCommunity(community, name);
        }

        // A USM user joins a group the way a device is assigned a watch: by whichever link the directory
        // keeps. Both, because only one of them is usually there -- `memberOf` is Active Directory's
        // back-link, `member` is what the group itself stores and what OpenLDAP has.
        ILookup<string, string> membership = LdapNames.Membership(entries, map, options.Groups);
        foreach (LdapEntry user in entries.Where(entry => map.UserClass is { Length: > 0 } && entry.Is(map.UserClass)))
            foreach (string group in user.Values(map.MemberOf).Select(LdapNames.RdnValue).Concat(membership[user.Dn]).Distinct(StringComparer.OrdinalIgnoreCase))
                if (options.Groups.Means(group) is ("vacm", string joined))
                    vacm.AddUser(user.Value(map.Name) ?? user.Rdn, joined);

        return vacm;
    }
}

/// <summary>The directory as one agent's access control.</summary>
public static class LdapVacmAgentBuilderExtensions
{
    /// <summary>
    /// Read this agent's VACM — views, grants, communities and the users in each group — from the directory,
    /// resolving view names through the MIB the container holds:
    /// <c>services.AddSnmpAgent("sim", …).AddDirectoryVacm(directory)</c>.
    /// </summary>
    /// <remarks>
    /// On the agent's builder rather than the service collection: VACM decides what <i>one</i> agent shows, so
    /// two agents can hold two directories' views, and nothing has to wrap the agent by hand.
    /// </remarks>
    /// <param name="builder">The agent.</param>
    /// <param name="options">The directory, described once and shared with <c>AddFathomDirectory</c> and <c>AddSnmpDirectoryUsers</c>.</param>
    public static ISnmpAgentBuilder AddDirectoryVacm(this ISnmpAgentBuilder builder, LdapDirectoryOptions options)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(options);
        return builder.AddVacm(provider => LdapVacm.Read(options, provider.GetService<SnmpMib>()));
    }

    /// <summary>Read this agent's VACM from the directory <paramref name="configure"/> describes.</summary>
    /// <param name="builder">The agent.</param>
    /// <param name="configure">The directory.</param>
    public static ISnmpAgentBuilder AddDirectoryVacm(this ISnmpAgentBuilder builder, Action<LdapDirectoryOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var options = new LdapDirectoryOptions();
        configure(options);
        return builder.AddDirectoryVacm(options);
    }
}
