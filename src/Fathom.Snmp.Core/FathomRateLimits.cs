// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Threading.RateLimiting;
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>What a target may be asked at once, and how often — shared by every channel to it.</b> The framework's
/// <see cref="PartitionedRateLimiter{TResource}"/>, partitioned by the target's address and its words: a
/// concurrency partition for <see cref="FathomTargetResilience.InFlight"/> (that many exchanges outstanding, the rest
/// queued oldest first, never refused) chained with a token bucket for <see cref="FathomTargetResilience.Rate"/> (that
/// many exchanges a second, the rest queued). One per container, so the tree's channel and a cmdlet's channel
/// to the same device draw on the same permits — the limit is the device's, not the caller's.
/// </summary>
public sealed class FathomRateLimits : IDisposable
{
    private static readonly IPEndPoint Nowhere = new(IPAddress.None, 0);
    private readonly PartitionedRateLimiter<Asked> _limiter;

    // What a permit is asked for: a device, by the address it resolved to, and the words that limit it.
    private readonly record struct Asked(IPEndPoint? EndPoint, FathomTargetResilience Words);

    /// <summary>The limits, empty until a target with a word asks.</summary>
    public FathomRateLimits()
    {
        PartitionedRateLimiter<Asked> inFlight = PartitionedRateLimiter.Create<Asked, (IPEndPoint EndPoint, int Permits)>(asked =>
            asked.Words.InFlight is { } permits && asked.EndPoint is { } endPoint
                ? RateLimitPartition.GetConcurrencyLimiter((endPoint, permits), key => new ConcurrencyLimiterOptions
                {
                    PermitLimit = key.Item2,
                    QueueLimit = int.MaxValue,
                    QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                })
                : RateLimitPartition.GetNoLimiter((Nowhere, 0)));

        PartitionedRateLimiter<Asked> rate = PartitionedRateLimiter.Create<Asked, (IPEndPoint EndPoint, double Rate)>(asked =>
            asked.Words.Rate is { } perSecond && perSecond > 0 && asked.EndPoint is { } endPoint
                ? RateLimitPartition.GetTokenBucketLimiter((endPoint, perSecond), key => Bucket(key.Item2))
                : RateLimitPartition.GetNoLimiter((Nowhere, 0d)));

        _limiter = PartitionedRateLimiter.CreateChained(inFlight, rate);
    }

    /// <summary>A permit to ask <paramref name="target"/> once, waited for when it has to be.</summary>
    /// <param name="target">Which device, by the address it resolved to.</param>
    /// <param name="resilience">The words that limit it.</param>
    /// <param name="cancellationToken">Ends the wait.</param>
    public ValueTask<RateLimitLease> AcquireAsync(SnmpTarget target, FathomTargetResilience resilience, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(resilience);
        return _limiter.AcquireAsync(new Asked(target.TryGetResolvedEndPoint(out IPEndPoint? endPoint) ? endPoint : null, resilience), 1, cancellationToken);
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
