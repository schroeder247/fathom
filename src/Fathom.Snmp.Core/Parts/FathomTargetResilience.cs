// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Immutable;

namespace Fathom;

/// <summary>
/// <b>How hard to try a target</b>, beyond what SNMP itself says (the timeout and retransmit count on
/// <see cref="Snmp.SnmpTarget"/>, RFC 3413's <c>snmpTargetAddrTimeout</c> and <c>snmpTargetAddrRetryCount</c>): a breaker,
/// a deadline over a whole exchange, the most exchanges in flight or a second, and the named pipelines in force. These
/// are Fathom's words, so they travel beside the target rather than on it, and a target's pipeline is built from them.
/// </summary>
/// <param name="Breaker">The circuit breaker guarding the target, or <see langword="null"/> for none.</param>
/// <param name="Deadline">The most a whole exchange may take, retransmits included, or <see langword="null"/> for no bound.</param>
/// <param name="InFlight">The most exchanges the target may have outstanding at once; unbounded when <see langword="null"/>. Others wait their turn.</param>
/// <param name="Rate">The most exchanges a second the target may be asked; unbounded when <see langword="null"/>. Others wait their turn.</param>
public sealed record FathomTargetResilience(FathomBreaker? Breaker = null, TimeSpan? Deadline = null, int? InFlight = null, double? Rate = null)
{
    /// <summary>No words: the bare exchange, retransmits aside.</summary>
    public static FathomTargetResilience None { get; } = new();

    /// <summary>
    /// The named resilience pipelines in force (the configuration's <c>Resilience</c> section), in the order they wrap
    /// the exchange, outermost first. Empty when none is assigned: the words above shape it.
    /// </summary>
    public ImmutableList<string> Pipelines { get; init; } = [];

    /// <summary>Whether nothing is said: no breaker, no bounds, no named pipeline.</summary>
    public bool IsEmpty => Breaker is null && Deadline is null && InFlight is null && Rate is null && Pipelines.IsEmpty;

    /// <summary>Whether <paramref name="other"/> says the same, the pipelines compared by name, case ignored.</summary>
    /// <param name="other">The words to compare with.</param>
    public bool Equals(FathomTargetResilience? other)
        => other is not null
           && Equals(Breaker, other.Breaker) && Deadline == other.Deadline && InFlight == other.InFlight && Rate == other.Rate
           && Pipelines.SequenceEqual(other.Pipelines, StringComparer.OrdinalIgnoreCase);

    /// <inheritdoc/>
    public override int GetHashCode()
        => HashCode.Combine(Breaker, Deadline, InFlight, Rate,
            Pipelines.Aggregate(0, static (all, name) => HashCode.Combine(all, StringComparer.OrdinalIgnoreCase.GetHashCode(name))));
}

/// <summary>
/// The circuit breaker a target's words describe: what share of exchanges may fail, over what window holding
/// at least how many, before the target is left alone for how long. A value record, so two targets shaped
/// alike compare alike.
/// </summary>
/// <param name="FailureRatio">The share of failed exchanges that opens the circuit, between 0 and 1.</param>
/// <param name="MinimumThroughput">How many exchanges the window must hold before the ratio counts.</param>
/// <param name="SamplingDuration">The window the ratio is measured over.</param>
/// <param name="BreakDuration">How long the circuit stays open before one exchange probes again.</param>
public sealed record FathomBreaker(double FailureRatio, int MinimumThroughput, TimeSpan SamplingDuration, TimeSpan BreakDuration);
