// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Threading.RateLimiting;
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>What a target may be asked at once, and how often — shared by every channel to it.</b> The framework's
/// <see cref="PartitionedRateLimiter{TResource}"/>, partitioned by the target's address and its words: a
/// concurrency partition for <see cref="SnmpTarget.InFlight"/> (that many exchanges outstanding, the rest
/// queued oldest first, never refused) chained with a token bucket for <see cref="SnmpTarget.Rate"/> (that
/// many exchanges a second, the rest queued). One per container, so the tree's channel and a cmdlet's channel
/// to the same device draw on the same permits — the limit is the device's, not the caller's.
/// </summary>
public sealed class FathomRateLimits : IDisposable
{
    private static readonly IPEndPoint Nowhere = new(IPAddress.None, 0);
    private readonly PartitionedRateLimiter<SnmpTarget> _limiter;

    /// <summary>The limits, empty until a target with a word asks.</summary>
    public FathomRateLimits()
    {
        PartitionedRateLimiter<SnmpTarget> inFlight = PartitionedRateLimiter.Create<SnmpTarget, (IPEndPoint EndPoint, int Permits)>(target =>
            target.InFlight is { } permits && target.TryGetResolvedEndPoint(out IPEndPoint? endPoint)
                ? RateLimitPartition.GetConcurrencyLimiter((endPoint, permits), key => new ConcurrencyLimiterOptions
                {
                    PermitLimit = key.Item2,
                    QueueLimit = int.MaxValue,
                    QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                })
                : RateLimitPartition.GetNoLimiter((Nowhere, 0)));

        PartitionedRateLimiter<SnmpTarget> rate = PartitionedRateLimiter.Create<SnmpTarget, (IPEndPoint EndPoint, double Rate)>(target =>
            target.Rate is { } perSecond && perSecond > 0 && target.TryGetResolvedEndPoint(out IPEndPoint? endPoint)
                ? RateLimitPartition.GetTokenBucketLimiter((endPoint, perSecond), key => Bucket(key.Item2))
                : RateLimitPartition.GetNoLimiter((Nowhere, 0d)));

        _limiter = PartitionedRateLimiter.CreateChained(inFlight, rate);
    }

    /// <summary>A permit to ask <paramref name="target"/> once, waited for when it has to be.</summary>
    /// <param name="target">Whose limits.</param>
    /// <param name="cancellationToken">Ends the wait.</param>
    public ValueTask<RateLimitLease> AcquireAsync(SnmpTarget target, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        return _limiter.AcquireAsync(target, 1, cancellationToken);
    }

    // A rate of n a second is n tokens a second; a rate under one a second is one token every 1/n seconds.
    // Replenished by the partitioned limiter's own timer, which is what the framework's helpers arrange.
    private static TokenBucketRateLimiterOptions Bucket(double perSecond)
    {
        int tokens = perSecond >= 1 ? (int)Math.Ceiling(perSecond) : 1;
        TimeSpan period = perSecond >= 1 ? TimeSpan.FromSeconds(1) : TimeSpan.FromSeconds(1 / perSecond);
        return new TokenBucketRateLimiterOptions
        {
            TokenLimit = tokens,
            TokensPerPeriod = tokens,
            ReplenishmentPeriod = period,
            QueueLimit = int.MaxValue,
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            AutoReplenishment = false,
        };
    }

    /// <inheritdoc/>
    public void Dispose() => _limiter.Dispose();
}
