// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>A community per source network</b> — RFC 3415's <c>com2sec</c> arrangement as an agent decorator: the
/// network a request came from (the longest prefix that contains it) decides which community it must carry.
/// A request from a network that is listed and carries that network's community is vetted and handed on; one
/// from a listed network with any other community earns silence; one from no listed network is handed on
/// untouched, for the agent's own community to decide. The configuration says it under an agent as
/// <c>Communities: { 10.0.0.0/8: ops, 0.0.0.0/0: public }</c>; the framework's <see cref="IPNetwork"/> parses
/// the keys and answers <see cref="IPNetwork.Contains"/>.
/// </summary>
public sealed class SnmpNetworkCommunities : ISnmpAgent
{
    private readonly ISnmpAgent _inner;
    private readonly (IPNetwork Network, string Community)[] _communities;
    private readonly string? _fallback;

    /// <summary>The decorator over an agent.</summary>
    /// <param name="inner">The agent that answers.</param>
    /// <param name="communities">A community per network, in CIDR notation; the longest prefix wins.</param>
    /// <param name="fallback">
    /// The community a request from no listed network must carry — the configuration's single <c>Community</c>
    /// word. <see langword="null"/> asserts nothing here and leaves the decision to the agent inside, which
    /// is what a simulator served with no community wants.
    /// </param>
    public SnmpNetworkCommunities(ISnmpAgent inner, IReadOnlyDictionary<string, string> communities, string? fallback = null)
    {
        _fallback = fallback;
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        ArgumentNullException.ThrowIfNull(communities);
        _communities =
        [
            .. communities
                .Select(entry => (Network: IPNetwork.Parse(entry.Key), Community: entry.Value))
                .OrderByDescending(entry => entry.Network.PrefixLength),
        ];
    }

    /// <inheritdoc/>
    public ValueTask<SnmpMessage?> HandleAsync(SnmpMessage request, SnmpRequestContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        // A principal a decorator above already vetted (a write grant, RFC 3415's com2sec mapping) is handed on:
        // this decorator decides only what nothing above it has.
        if (context.PrincipalVetted) return _inner.HandleAsync(request, context, cancellationToken);

        if (context.SecurityModel is 1 or 2 && context.Source is { } source)
        {
            foreach ((IPNetwork network, string community) in _communities)
            {
                if (!network.Contains(source.Address)) continue;
                return string.Equals(community, context.SecurityName, StringComparison.Ordinal)
                    ? _inner.HandleAsync(request, context with { PrincipalVetted = true }, cancellationToken)
                    : ValueTask.FromResult<SnmpMessage?>(null);                                  // silence, as for any bad community
            }
        }

        // A request from no listed network is left to the single Community word, exactly as the Communities
        // map's own documentation says. Silence rather than an error for a wrong one: RFC 1157 §4.1 has no
        // status for it, and answering would confirm to a prober that this address is an agent.
        if (_fallback is not null && context.SecurityModel is 1 or 2)
            return string.Equals(_fallback, context.SecurityName, StringComparison.Ordinal)
                ? _inner.HandleAsync(request, context with { PrincipalVetted = true }, cancellationToken)
                : ValueTask.FromResult<SnmpMessage?>(null);

        return _inner.HandleAsync(request, context, cancellationToken);
    }
}
