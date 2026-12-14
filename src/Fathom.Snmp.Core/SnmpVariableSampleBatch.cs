// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Collections;

namespace Fathom;

/// <summary>
/// <b>A slice of the stream: target × oid × one window of time.</b> What the firehose becomes when it is
/// cut into windows — the samples whose <see cref="SnmpVariableSample.At"/> fell between <see cref="Start"/>
/// and <see cref="End"/>, in arrival order. Each axis keeps its verb: <see cref="For"/> narrows to a target
/// (and folds to its latest state, a <see cref="SnmpVariableSet"/>, so <see cref="SnmpVariableSet.Diff"/>
/// compares two windows), <see cref="Subtree"/> narrows the tree, LINQ does the rest.
/// </summary>
public sealed class SnmpVariableSampleBatch : IReadOnlyList<SnmpVariableSample>
{
    private readonly SnmpVariableSample[] _samples;

    /// <summary>The window and what fell in it.</summary>
    /// <param name="start">When the window opened, inclusive.</param>
    /// <param name="width">How long it stayed open.</param>
    /// <param name="samples">The samples, in arrival order.</param>
    public SnmpVariableSampleBatch(DateTimeOffset start, TimeSpan width, IEnumerable<SnmpVariableSample> samples)
    {
        Start = start;
        Width = width;
        _samples = [.. samples ?? throw new ArgumentNullException(nameof(samples))];
    }

    /// <summary>When the window opened, inclusive.</summary>
    public DateTimeOffset Start { get; }

    /// <summary>How long it stayed open.</summary>
    public TimeSpan Width { get; }

    /// <summary>When it closed, exclusive.</summary>
    public DateTimeOffset End => Start + Width;

    /// <inheritdoc/>
    public int Count => _samples.Length;

    /// <inheritdoc/>
    public SnmpVariableSample this[int index] => _samples[index];

    /// <summary>The targets that reported in this window, in first-seen order.</summary>
    public IReadOnlyList<string> Targets => [.. _samples.Select(sample => sample.Target).OfType<string>().Distinct()];

    /// <summary>The last sample of each (target, object) in the window — the state at <see cref="End"/>.</summary>
    public IReadOnlyList<SnmpVariableSample> Latest
        => [.. _samples.GroupBy(sample => (sample.Target, sample.Object.Oid)).Select(group => group.Last())];

    /// <summary>
    /// One target's latest state in this window, as a value set: the last value of each object it reported,
    /// so two windows compare with <see cref="SnmpVariableSet.Diff"/>.
    /// </summary>
    /// <param name="target">The target's name.</param>
    /// <param name="mib">The names the set answers in; the standard corpus when <see langword="null"/>.</param>
    public SnmpVariableSet For(string target, SnmpMib? mib = null)
        => SnmpVariableSet.From(_samples.Where(sample => string.Equals(sample.Target, target, StringComparison.OrdinalIgnoreCase)), mib);

    /// <summary>The window narrowed to the objects under <paramref name="branch"/>.</summary>
    /// <param name="branch">The prefix, by name or OID.</param>
    /// <param name="mib">What a name resolves against; the standard corpus when <see langword="null"/>.</param>
    public SnmpVariableSampleBatch Subtree(SnmpObjectReference branch, SnmpMib? mib = null)
    {
        SnmpObjectReference prefix = (mib ?? SnmpMib.Default).Resolve(branch);
        return new(Start, Width, _samples.Where(sample => prefix.Covers(sample.Object)));
    }

    /// <inheritdoc/>
    public IEnumerator<SnmpVariableSample> GetEnumerator() => ((IEnumerable<SnmpVariableSample>)_samples).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <inheritdoc/>
    public override string ToString() => $"[{Start:HH:mm:ss.fff}, {End:HH:mm:ss.fff}) {Count} sample(s) from {Targets.Count} target(s)";
}
