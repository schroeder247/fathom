// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Immutable;
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>The reach words, settled: one cascade for the whole tree.</b> Every level that can say how a device is
/// reached — the environment, a scope, the target's own row, a discovery block, a policy — says it with the
/// same words (<see cref="ISnmpReachWords"/>), and this is the one place two levels are laid over each other:
/// the nearer level's word where it has one, the level above's where it does not.
/// </summary>
/// <remarks>
/// Written once, because it was written three times and the three disagreed about where a scope's timeout
/// reached. A word left <see langword="null"/> at every level is settled to its default where the target is
/// built (<see cref="FathomEnvironmentComposition.ToTarget"/>), and nowhere before, so a level that says nothing
/// costs nothing and overrides nothing.
/// </remarks>
internal sealed record SnmpReach(
    string? Community = null,
    SnmpVersion? Version = null,
    string? User = null,
    int? Port = null,
    TimeSpan? Timeout = null,
    int? Retries = null,
    int? MaxRepetitions = null,
    FathomBreakerOptions? Breaker = null,
    TimeSpan? Deadline = null,
    int? InFlight = null,
    double? Rate = null,
    ImmutableList<string>? Resilience = null)
{
    /// <summary>Nothing said at all.</summary>
    public static SnmpReach None { get; } = new();

    /// <summary>
    /// <b>Who said each word</b>: the word's name (<c>Timeout</c>, <c>Community</c>) to the level that said it —
    /// <c>environment lab</c>, <c>scope lab/dc-a</c>, <c>target row</c>. Carried through <see cref="Over"/> beside the
    /// words themselves, so the cascade that settles a word is the one that remembers where it came from, and an
    /// operator asking why a device has a timeout reads the answer composition already reached
    /// (<see cref="FathomContext.GetEffectiveSettings"/>). A word no level said has no entry: its origin is the default.
    /// </summary>
    public ImmutableDictionary<string, string> Origins { get; init; } = ImmutableDictionary<string, string>.Empty;

    /// <summary>What a level says about reaching the devices beneath it.</summary>
    /// <param name="words">The level.</param>
    /// <param name="origin">What to call the level when asked where a word came from.</param>
    public static SnmpReach Of(ISnmpReachWords? words, string? origin = null) => words is null ? None : new SnmpReach(
        words.Community, words.Version, words.User, null,
        words.Timeout, words.Retries, words.MaxRepetitions, words.Breaker, words.Deadline, words.InFlight, words.Rate,
        Named(words.Resilience)).Said(origin);

    // An empty list says nothing, so the level above's stands; a list that names any pipeline is the whole answer.
    private static ImmutableList<string>? Named(IList<string> names) => names.Count == 0 ? null : [.. names];

    /// <summary>What a level says with its credential beside a channel block, as a target row and a discovery block do.</summary>
    /// <param name="community">The community, if the level names one.</param>
    /// <param name="version">The version, if the level names one.</param>
    /// <param name="user">The USM user, if the level names one.</param>
    /// <param name="channel">The level's wire words, if it has any.</param>
    /// <param name="origin">What to call the level when asked where a word came from.</param>
    public static SnmpReach Of(string? community, SnmpVersion? version, string? user, SnmpChannelOptions? channel, string? origin = null) => new SnmpReach(
        community, version, user, channel?.Port,
        channel?.Timeout, channel?.Retries, channel?.MaxRepetitions, channel?.Breaker, channel?.Deadline, channel?.InFlight, channel?.Rate).Said(origin);

    /// <summary>
    /// What a target row says: its credential and wire words, and its <c>Channel</c> block's. The validator
    /// refuses a word said in both, so which of the two is laid over the other never decides anything.
    /// </summary>
    /// <param name="row">The row.</param>
    public static SnmpReach Of(SnmpTargetOptions row)
        => Of(row.Community, row.Version, row.User, row.Channel, Row).Over(Of((ISnmpReachWords)row, Row));

    /// <summary>The pipelines as one word, for an operator reading where it came from.</summary>
    public string? ResilienceText => Resilience is { } names ? string.Join(", ", names) : null;

    /// <summary>The origin of a word a target's own row said.</summary>
    public const string Row = "target row";

    /// <summary>This level's words laid over the level above's: the nearest word wins, and an unsaid one is inherited.</summary>
    /// <param name="above">What the levels above settled.</param>
    public SnmpReach Over(SnmpReach? above) => above is null ? this : new SnmpReach(
        Community ?? above.Community,
        Version ?? above.Version,
        User ?? above.User,
        Port ?? above.Port,
        Timeout ?? above.Timeout,
        Retries ?? above.Retries,
        MaxRepetitions ?? above.MaxRepetitions,
        Breaker ?? above.Breaker,
        Deadline ?? above.Deadline,
        InFlight ?? above.InFlight,
        Rate ?? above.Rate,
        Resilience ?? above.Resilience)
    { Origins = above.Origins.SetItems(Origins) };

    // Every word this level said, attributed to it.
    private SnmpReach Said(string? origin)
    {
        if (origin is null) return this;
        ImmutableDictionary<string, string>.Builder said = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
        foreach ((string word, bool spoken) in (ReadOnlySpan<(string, bool)>)[
            (nameof(Community), Community is not null), (nameof(Version), Version is not null), (nameof(User), User is not null),
            (nameof(Port), Port is not null), (nameof(Timeout), Timeout is not null), (nameof(Retries), Retries is not null),
            (nameof(MaxRepetitions), MaxRepetitions is not null), (nameof(Breaker), Breaker is not null),
            (nameof(Deadline), Deadline is not null), (nameof(InFlight), InFlight is not null), (nameof(Rate), Rate is not null),
            (nameof(Resilience), Resilience is not null)])
            if (spoken) said[word] = origin;
        return this with { Origins = said.ToImmutable() };
    }
}
