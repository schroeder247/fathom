// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;

namespace Fathom;

/// <summary>The one SET a target and its branches send through the source they were given.</summary>
internal static class SnmpWrites
{
    /// <summary>Write through <paramref name="source"/>, naming a scalar's one instance and what comes back as a read does.</summary>
    /// <param name="source">The source, when it can be written.</param>
    /// <param name="mib">What names the objects; <see langword="null"/> for positions only.</param>
    /// <param name="node">Who is asked, for the message.</param>
    /// <param name="values">The bindings.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    /// <exception cref="NotSupportedException">The source only answers reads.</exception>
    internal static IAsyncEnumerable<SnmpVariableSample> Through(
        ISnmpWritable? source, SnmpMib? mib, string node, IReadOnlyList<Varbind> values, CancellationToken cancellationToken)
    {
        if (source is null) throw new NotSupportedException($"'{node}' reads its device through something that cannot be written; give it a channel");
        if (mib is null) return source.SetAsync(values, cancellationToken);
        Varbind[] written = [.. values.Select(value => value with { Oid = mib.Instance(new SnmpObjectReference(value.Oid)).Oid })];
        return source.SetAsync(written, cancellationToken).Select(sample => sample.Deserialized(mib));
    }
}
