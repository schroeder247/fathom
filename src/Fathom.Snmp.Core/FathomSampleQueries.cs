// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics.CodeAnalysis;

namespace Fathom;

/// <summary>
/// <b>A query written as text, over any stream of samples.</b> The predicate grammar used to live on
/// <c>FathomDataPlane</c>, which meant it applied to a watched stream and nothing else — and a watch is only a
/// read repeated on an interval. The same words now filter a one-time read, a walk, a table, replayed
/// history and the live plane, because all five are the same <see cref="IAsyncEnumerable{T}"/> of samples.
/// </summary>
/// <remarks>
/// <para>
/// <c>await foreach (var s in env.GetAsync(["sysDescr"]).Where("Value.ToString().Contains(\"Linux\")"))</c>
/// </para>
/// <para>
/// Extensions rather than members, because the query is a fact about a <i>stream of samples</i> and not
/// about any of the things that produce one. Nothing had to be told about it: the plane keeps the surface it
/// had, and every other source gained it without a line.
/// </para>
/// <para>
/// The text is a Dynamic LINQ expression over <see cref="SnmpVariableSample"/>, so a member is reached by
/// name — <c>Target</c>, <c>Object.Name</c>, <c>Value.ToInt64()</c>. Two limits worth knowing: the parser
/// has no syntax for a generic call, so a value is read through its named conversions rather than
/// <c>As&lt;int&gt;()</c>; and it refuses <c>Object.ToString()</c> as inaccessible, so text is compared with
/// the declared overload — <c>Value.ToString(null).Contains("Linux")</c>.
/// </para>
/// </remarks>
public static class FathomSampleQueries
{
    /// <summary>Keep the samples a text predicate matches.</summary>
    /// <param name="samples">Any stream of samples — a read, a walk, a table, a watch, replayed history.</param>
    /// <param name="predicate">
    /// The filter, e.g. <c>Target == "core-1" &amp;&amp; Value.ToInt64() &gt; 1000</c>. Empty keeps everything,
    /// so a query string a caller left blank means "no filter" rather than "nothing".
    /// </param>
    /// <exception cref="ArgumentException">The text is not a predicate over a sample; the message says where it went wrong.</exception>
    [RequiresDynamicCode("Compiles a predicate from text at run time, which Native AOT cannot compile ahead of time. Use Where(Func<SnmpVariableSample, bool>) with a lambda instead.")]
    [RequiresUnreferencedCode("Binds members named in text at run time, which a trimmer cannot see. Use Where(Func<SnmpVariableSample, bool>) with a lambda instead.")]
    public static IAsyncEnumerable<SnmpVariableSample> Where(this IAsyncEnumerable<SnmpVariableSample> samples, string predicate)
    {
        ArgumentNullException.ThrowIfNull(samples);
        ArgumentNullException.ThrowIfNull(predicate);
        return string.IsNullOrWhiteSpace(predicate) ? samples : samples.Where(FathomPredicates.Compile(predicate));
    }

    /// <summary>Project each sample through a text selector — <c>new(Target, Object.Name as Name, Value)</c>.</summary>
    /// <param name="samples">Any stream of samples.</param>
    /// <param name="selector">The projection.</param>
    /// <exception cref="ArgumentException">The text is not a projection over a sample.</exception>
    [RequiresDynamicCode("Compiles a projection from text at run time, which Native AOT cannot compile ahead of time. Use Select with a lambda instead.")]
    [RequiresUnreferencedCode("Binds members named in text at run time, which a trimmer cannot see. Use Select with a lambda instead.")]
    public static IAsyncEnumerable<object?> Select(this IAsyncEnumerable<SnmpVariableSample> samples, string selector)
    {
        ArgumentNullException.ThrowIfNull(samples);
        ArgumentNullException.ThrowIfNull(selector);
        return samples.Select(FathomPredicates.Project(selector));
    }
}
