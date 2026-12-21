// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0

namespace Fathom;

/// <summary>
/// <b>Anything that can be asked for values.</b> A channel, a variable branch, a target, a scope and the
/// whole environment answer this identically, so a caller never learns a second vocabulary descending the tree
/// and a decorator written for one level composes at any other.
/// </summary>
/// <remarks>
/// The return type is a stream at every level, including the bottom. That is deliberate: a read of forty
/// objects across six targets is samples arriving, not a list that must complete before the first one is
/// usable. Materialising is a choice the caller makes, never a fork in the type system.
/// </remarks>
public interface ISnmpQueryable
{
    /// <summary>Read the named objects from everything beneath this node.</summary>
    /// <param name="objects">What to read.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    IAsyncEnumerable<SnmpVariableSample> GetAsync(
        IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken = default);

    /// <summary>Walk a subtree of everything beneath this node.</summary>
    /// <param name="root">The subtree to walk.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    IAsyncEnumerable<SnmpVariableSample> WalkAsync(
        SnmpObjectReference root, CancellationToken cancellationToken = default);
}
