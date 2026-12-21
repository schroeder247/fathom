// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0

namespace Fathom;

/// <summary>
/// What one level wants to say about a plan passing through it. Every member is nullable, and that is the
/// mechanism rather than a convenience: a level with nothing to say leaves them null, the plan passes through
/// unchanged, and no node has to know whether it is the one being overridden.
/// </summary>
/// <remarks>
/// Only the words a <i>plan</i> carries: how often, and how wide the first ticks spread. How the wire behaves —
/// timeout, retransmits, the breaker — is settled on the target's channel once (<see cref="SnmpReach"/>), because a
/// device has one conversation however many branches poll it, and a branch's word about it reached nothing.
/// </remarks>
/// <param name="Interval">How often to poll, when this level decides that.</param>
/// <param name="Stagger">
/// How <b>widely</b> to spread the first tick across the children of this level — a width, not an offset.
/// A scope holding five hundred targets that all tick together is a stampede the targets see, not a detail,
/// and the level that knows how many children there are is the only one that can spread them: it divides
/// this width among them and hands each child its own <c>Offset</c>.
/// </param>
public sealed record FathomPollOverrides(
    TimeSpan? Interval = null,
    TimeSpan? Stagger = null);
