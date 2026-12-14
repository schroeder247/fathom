// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Collections.Frozen;
using System.Net;
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>Who may write an agent, as the configuration says it</b> — net-snmp's <c>rwcommunity</c> and <c>rwuser</c>
/// as an agent decorator. A community-model request carrying the write community, or a USM request from one of
/// the write users, is handed on vetted and with the whole write view (<see cref="SnmpRequestContext.WriteView"/>),
/// which the agent inside honours before its own words; every other request is handed on untouched, so a read
/// community still reads and is still refused a SET. The configuration says it under an agent as
/// <c>WriteCommunity: private</c> and <c>WriteUsers: [ops]</c>; a decorator because the agent code supplied
/// arrives already built, the same reason the read community is one (<see cref="SnmpNetworkCommunities"/>).
/// </summary>
/// <remarks>
/// <para>
/// <b>Never wider than the read restrictions.</b> A network the read side lists (<c>Communities</c>) is restricted:
/// a request from it writes only with a write community stated for that network (<c>WriteCommunities</c>), the
/// longest prefix across both maps deciding which network it is from. The agent-wide write community is, like the
/// agent-wide read community, the word for a request from no listed network — so restricting a network to one
/// community can never be undone by naming a write community.
/// </para>
/// A write view an access-control decorator inside grants (VACM) still decides: it sees the request after this
/// one, and a community it does not map is refused there as any unmapped community is.
/// </remarks>
public sealed class SnmpWriteGrants : ISnmpAgent
{
    private static readonly Func<Oid, bool> Everything = static _ => true;
    private readonly ISnmpAgent _inner;
    private readonly string? _community;
    private readonly FrozenSet<string> _users;
    private readonly (IPNetwork Network, string? Community)[] _networks;

    /// <summary>The decorator over an agent.</summary>
    /// <param name="inner">The agent that answers.</param>
    /// <param name="community">The community whose SET is applied, which may also read; none when <see langword="null"/>.</param>
    /// <param name="users">The USM users whose SET is applied; none when <see langword="null"/>.</param>
    /// <param name="networks">A write community per source network, in CIDR notation; the longest matching prefix wins.</param>
    /// <param name="restricted">The networks the read side restricts (CIDR), from which only a network's own write community writes.</param>
    public SnmpWriteGrants(
        ISnmpAgent inner,
        string? community,
        IEnumerable<string>? users = null,
        IReadOnlyDictionary<string, string>? networks = null,
        IEnumerable<string>? restricted = null)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _community = community;
        // A user name is a key (RFC 3414 §2.4: compared octet for octet), so the grant is a set keyed ordinally.
        _users = users?.ToFrozenSet(StringComparer.Ordinal) ?? FrozenSet<string>.Empty;

        // One list of every listed network, each with the write community stated for it (none for a network only the
        // read side lists), longest prefix first, so the first that contains a source is the network it is from.
        var listed = new Dictionary<IPNetwork, string?>();
        foreach (string network in restricted ?? []) listed.TryAdd(IPNetwork.Parse(network), null);
        foreach ((string network, string writes) in networks ?? new Dictionary<string, string>()) listed[IPNetwork.Parse(network)] = writes;
        _networks = [.. listed.Select(entry => (entry.Key, entry.Value)).OrderByDescending(entry => entry.Key.PrefixLength)];
    }

    /// <inheritdoc/>
    public ValueTask<SnmpMessage?> HandleAsync(SnmpMessage request, SnmpRequestContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        bool granted = context.SecurityModel switch
        {
            1 or 2 => Writes(context),
            3 => _users.Contains(context.SecurityName),
            _ => false,
        };

        return _inner.HandleAsync(
            request,
            granted ? context with { PrincipalVetted = true, WriteView = context.WriteView ?? Everything } : context,
            cancellationToken);
    }

    // The write community for where the request came from: its listed network's own, else the agent-wide one.
    private bool Writes(SnmpRequestContext context)
    {
        string? allowed = _community;
        if (context.Source is { } source)
        {
            foreach ((IPNetwork network, string? community) in _networks)
            {
                if (!network.Contains(source.Address)) continue;
                allowed = community;                                                     // a restricted network with none writes with none
                break;
            }
        }

        return allowed is not null && string.Equals(context.SecurityName, allowed, StringComparison.Ordinal);
    }
}
