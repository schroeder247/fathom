// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
namespace Fathom;

/// <summary>
/// <b>The SDK's own questions of a device</b> -- what it is (identify), who is on its ports (LLDP), who it routes with,
/// and so what an exploration follows -- read from each device whole. A target's <c>Variables</c> say what it is read and
/// polled for, and every read of the caller's keeps to them; these questions are not the caller's reads of its data, and
/// a configuration that names <c>ifTable</c> must not thereby leave its devices unidentified and its neighbours unheard.
/// Through each target's own reader, so they are logged, limited and broken as every read of it is
/// (<see cref="FathomQuery.OfWholeDevices"/>); on a channel, which has no branches, an ordinary read.
/// </summary>
internal static class FathomTreeQuestions
{
    /// <summary>These objects, from every device beneath, whole.</summary>
    /// <param name="source">A channel, a target, a scope, the environment.</param>
    /// <param name="objects">What to read.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the sockets.</param>
    internal static IAsyncEnumerable<SnmpVariableSample> GetWholeAsync(this ISnmpQueryable source, IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken)
        => FathomQuery.Over(source).Get([.. objects]).OfWholeDevices().WithCancellation(cancellationToken);

    /// <summary>A subtree, walked on every device beneath, whole.</summary>
    /// <param name="source">A channel, a target, a scope, the environment.</param>
    /// <param name="root">The subtree.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the sockets.</param>
    internal static IAsyncEnumerable<SnmpVariableSample> WalkWholeAsync(this ISnmpQueryable source, SnmpObjectReference root, CancellationToken cancellationToken)
        => FathomQuery.Over(source).Walk(root).OfWholeDevices().WithCancellation(cancellationToken);
}
