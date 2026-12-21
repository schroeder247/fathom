// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
namespace Fathom;

/// <summary>
/// <b>The words about the wire</b> — the conversation with a device rather than the device: how long one
/// exchange may take, how many retransmits, the breaker, the deadline, the bounds. Every level that can say
/// them says them with these names, and one cascade (<see cref="SnmpReach"/>) settles them, nearest wins.
/// </summary>
/// <remarks>
/// The same eight words were declared on eight types and merged by hand in three places, and one of those
/// merges disagreed with the others about which level a scope's timeout reached. Declared once here, a word
/// every level has is a word the SDK knows about once — the census audit — and there is one merge to be right.
/// </remarks>
public interface ISnmpWireWords
{
    /// <summary>How long one exchange may take.</summary>
    TimeSpan? Timeout { get; set; }

    /// <summary>How many retransmits.</summary>
    int? Retries { get; set; }

    /// <summary>
    /// How many successors each GETBULK step of a walk asks for — GETBULK's max-repetitions (RFC 3416 §4.2.3);
    /// the SDK's 25 when no level says. A walk halves it for the rest of the walk when the agent answers
    /// <c>tooBig</c>.
    /// </summary>
    int? MaxRepetitions { get; set; }

    /// <inheritdoc cref="FathomBreakerOptions"/>
    FathomBreakerOptions? Breaker { get; set; }

    /// <summary>The most a whole exchange may take, retransmits included; unbounded when unset.</summary>
    TimeSpan? Deadline { get; set; }

    /// <summary>The most exchanges one target may have outstanding at once; unbounded when unset.</summary>
    int? InFlight { get; set; }

    /// <summary>The most exchanges a second one target may be asked; unbounded when unset. The rest wait their turn.</summary>
    double? Rate { get; set; }
}

/// <summary>
/// <b>The words about reaching a device</b>: the credential and the version beside the wire words. A tree
/// carries reach — a site's community, a region's USM user, a WAN's timeouts — and it cascades down, nearest
/// wins, which is the one thing a place in the tree is for.
/// </summary>
public interface ISnmpReachWords : ISnmpWireWords
{
    /// <summary>The community, for v1 and v2c.</summary>
    string? Community { get; set; }

    /// <summary>Which protocol version.</summary>
    Snmp.SnmpVersion? Version { get; set; }

    /// <summary>The USM user, by the name the security section gives it. Naming one means v3.</summary>
    string? User { get; set; }

    /// <summary>
    /// The named resilience pipelines (the configuration's <c>Resilience</c> section) every exchange with the devices
    /// beneath is made through, outermost first. Like every reach word the nearest level that says it wins, the
    /// whole list; one that says nothing inherits the level above's.
    /// </summary>
    IList<string> Resilience { get; }
}

/// <summary>
/// <b>What a scope can say.</b> An environment and every scope beneath it hold the same words, because an
/// environment <i>is</i> a scope — the outermost one of its address space. This is that fact, written where
/// the compiler can use it: the fluent verbs are generic over it, so they are written once and chain from
/// either receiver without losing its type.
/// </summary>
/// <remarks>
/// It carries no behaviour and no words of its own. A member here is a member both option classes already
/// have, with the same name and the same type — the interface states the overlap, it does not create it.
/// </remarks>
public interface IFathomScopeWords : IFathomLevelWords
{
    /// <summary>What to call it; the configuration key when this is not set.</summary>
    string? Name { get; set; }

    /// <summary>The scopes beneath this one.</summary>
    IDictionary<string, FathomScopeOptions> Scopes { get; }

    /// <summary>The targets held here, by name: the key is the target's name, and its address when it states none.</summary>
    IDictionary<string, SnmpTargetOptions> Targets { get; }

    /// <inheritdoc cref="FathomDiscoverOptions"/>
    FathomDiscoverOptions? Discover { get; set; }
}

/// <summary>
/// <b>What every level of the tree says</b> — an environment, a scope, a target alike: how to reach what is beneath
/// (<see cref="ISnmpReachWords"/>), how often it polls, what it pulls, which policies are in force there and which it
/// is exempt from. One level type: the three differ only in what they hold beneath them.
/// </summary>
public interface IFathomLevelWords : ISnmpReachWords
{
    /// <summary>How often everything beneath polls, unless something nearer says otherwise, for a variable that names no cadence of its own.</summary>
    TimeSpan? Interval { get; set; }

    /// <summary>How wide to spread the first ticks of everything beneath.</summary>
    TimeSpan? Stagger { get; set; }

    /// <inheritdoc cref="FathomLoggingOptions"/>
    FathomLoggingOptions? Logging { get; set; }

    /// <summary>What every target beneath pulls, added to whatever the levels above pull: the variables, each its objects and its cadence.</summary>
    IList<SnmpVariableOptions> Variables { get; }

    /// <summary>The policies assigned here, by name: in force for everything beneath.</summary>
    IList<string> Policies { get; }

    /// <summary>The policies everything beneath is exempt from, by name, whatever assigned them above.</summary>
    IList<string> Exempt { get; }
}
