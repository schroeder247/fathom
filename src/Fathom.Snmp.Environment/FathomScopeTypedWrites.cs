// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>The typed write, across a scope: every device beneath it, one typed answer per device, by name.</b>
/// <c>await site.SetAsync(SnmpV2Mib.SysContact, "noc@example.net")</c> is one SET to every device in the site, all at once.
/// </summary>
/// <remarks>
/// <para>
/// The other half of <see cref="FathomScopeTypedReads"/>, with one difference. A read leaves out a device that failed; a
/// write must not, because a device left out of the answer reads as a device that was written. Every device is tried, and
/// if any of them did not take the value the write throws <see cref="FathomSetException"/>, which names the ones that
/// failed, with why, and the ones that were written. An answer that comes back is every device's.
/// </para>
/// <para>
/// A target is a scope of one and keeps its single answer, as its reads do. For the outcomes as they arrive, and several
/// objects in one SET, <see cref="ISnmpWritable.SetAsync"/> is the same write as a stream.
/// </para>
/// </remarks>
public static class FathomScopeTypedWrites
{
    /// <summary>Write a scalar on every device in the scope, and answer what each now holds, by the device's name.</summary>
    /// <typeparam name="T">The scalar's type.</typeparam>
    /// <param name="scope">The scope: an environment, a site, the root.</param>
    /// <param name="scalar">The scalar.</param>
    /// <param name="value">The value to write.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the sockets.</param>
    /// <exception cref="FathomSetException">Some devices did not take the write; the others did.</exception>
    /// <exception cref="InvalidOperationException">Two devices beneath have one name, so nothing was sent.</exception>
    public static ValueTask<IReadOnlyDictionary<string, T>> SetAsync<T>(this IFathomScope scope, MibScalar<T> scalar, T value, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scalar);
        return WriteAsync(scope, $"{scalar.Name}.0", scalar.Instance.ToOid(), scalar.Syntax, value, cancellationToken);
    }

    /// <summary>Write one cell of a table on every device in the scope, and answer what each now holds, by the device's name.</summary>
    /// <typeparam name="TRow">The row type.</typeparam>
    /// <typeparam name="T">The column's type.</typeparam>
    /// <param name="scope">The scope.</param>
    /// <param name="column">The column.</param>
    /// <param name="index">The row's INDEX, the same row on every device.</param>
    /// <param name="value">The value to write.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the sockets.</param>
    /// <exception cref="FathomSetException">Some devices did not take the write; the others did.</exception>
    /// <exception cref="InvalidOperationException">Two devices beneath have one name, so nothing was sent.</exception>
    public static ValueTask<IReadOnlyDictionary<string, T>> SetAsync<TRow, T>(this IFathomScope scope, MibColumn<TRow, T> column, Oid index, T value, CancellationToken cancellationToken = default)
        where TRow : IMibRow<TRow>
    {
        ArgumentNullException.ThrowIfNull(column);
        return WriteAsync(scope, $"{column.Name}.{index}", column.Instance(index).ToOid(), column.Syntax, value, cancellationToken);
    }

    /// <summary>Write one cell on every device in the scope, its row named by its typed key.</summary>
    /// <typeparam name="TRow">The row type.</typeparam>
    /// <typeparam name="T">The column's type.</typeparam>
    /// <param name="scope">The scope.</param>
    /// <param name="column">The column.</param>
    /// <param name="key">The row, by its INDEX values.</param>
    /// <param name="value">The value to write.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the sockets.</param>
    /// <exception cref="FathomSetException">Some devices did not take the write; the others did.</exception>
    /// <exception cref="InvalidOperationException">Two devices beneath have one name, so nothing was sent.</exception>
    public static ValueTask<IReadOnlyDictionary<string, T>> SetAsync<TRow, T>(this IFathomScope scope, MibColumn<TRow, T> column, MibRowKey<TRow> key, T value, CancellationToken cancellationToken = default)
        where TRow : IMibRow<TRow>
        => scope.SetAsync(column, key.Index, value, cancellationToken);

    // ── a target is a scope of one, and keeps its single answer ─────────────────────────────────────

    /// <summary>Write a scalar on this target, and answer what it now holds.</summary>
    /// <typeparam name="T">The scalar's type.</typeparam>
    /// <param name="target">The target.</param>
    /// <param name="scalar">The scalar.</param>
    /// <param name="value">The value to write.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    /// <exception cref="SnmpException">The agent refused the write (an error-status), or did not answer.</exception>
    public static ValueTask<T> SetAsync<T>(this IFathomTargetNode target, MibScalar<T> scalar, T value, CancellationToken cancellationToken = default)
        => ((ISnmpWritable)target).SetAsync(scalar, value, cancellationToken);

    /// <summary>Write one cell of a table on this target, and answer what it now holds.</summary>
    /// <typeparam name="TRow">The row type.</typeparam>
    /// <typeparam name="T">The column's type.</typeparam>
    /// <param name="target">The target.</param>
    /// <param name="column">The column.</param>
    /// <param name="index">The row's INDEX.</param>
    /// <param name="value">The value to write.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    /// <exception cref="SnmpException">The agent refused the write (an error-status), or did not answer.</exception>
    public static ValueTask<T> SetAsync<TRow, T>(this IFathomTargetNode target, MibColumn<TRow, T> column, Oid index, T value, CancellationToken cancellationToken = default)
        where TRow : IMibRow<TRow>
        => ((ISnmpWritable)target).SetAsync(column, index, value, cancellationToken);

    /// <summary>Write one cell on this target, its row named by its typed key.</summary>
    /// <typeparam name="TRow">The row type.</typeparam>
    /// <typeparam name="T">The column's type.</typeparam>
    /// <param name="target">The target.</param>
    /// <param name="column">The column.</param>
    /// <param name="key">The row, by its INDEX values.</param>
    /// <param name="value">The value to write.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    /// <exception cref="SnmpException">The agent refused the write (an error-status), or did not answer.</exception>
    public static ValueTask<T> SetAsync<TRow, T>(this IFathomTargetNode target, MibColumn<TRow, T> column, MibRowKey<TRow> key, T value, CancellationToken cancellationToken = default)
        where TRow : IMibRow<TRow>
        => ((ISnmpWritable)target).SetAsync(column, key, value, cancellationToken);

    private static async ValueTask<IReadOnlyDictionary<string, T>> WriteAsync<T>(
        IFathomScope scope, string name, Oid instance, SmiType? syntax, T value, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        string[] devices = [.. scope.Targets.Select(node => node.Target.Name)];
        // The answer is by name, so a name two devices share would hide one's outcome behind the other's.
        if (devices.CountBy(static device => device, StringComparer.OrdinalIgnoreCase).FirstOrDefault(static device => device.Value > 1) is { Key: { } shared, Value: var count })
            throw new InvalidOperationException(
                $"{count} devices beneath '{scope.Name}' are named '{shared}', and the answer is one per name, so nothing was sent; write each through its own scope");

        Varbind binding = SnmpTypedWrites.Binding(name, instance, syntax, value);
        ILookup<string?, SnmpVariableSample> answers = await scope.SetAsync([binding], cancellationToken)
            .ToLookupAsync(static sample => sample.Target, StringComparer.OrdinalIgnoreCase, cancellationToken).ConfigureAwait(false);

        var held = new Dictionary<string, T>(StringComparer.OrdinalIgnoreCase);
        var failures = new Dictionary<string, Exception>(StringComparer.OrdinalIgnoreCase);
        foreach (string device in devices)
        {
            // A device that refused, one that answered nothing, and one whose answer is not the object's type all failed.
#pragma warning disable CA1031 // whatever a device failed with is its outcome, and the caller is told every one of them
            try { held[device] = SnmpTypedWrites.Answered<T>(name, instance, answers[device].FirstOrDefault()); }
            catch (Exception failure) { failures[device] = failure; }
#pragma warning restore CA1031
        }

        return failures.Count == 0 ? held : throw new FathomSetException(name, failures, held.Keys);
    }
}
