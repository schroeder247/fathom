// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>Writing an object whose type the build already knows</b>, the inverse of <see cref="SnmpTypedReads"/>:
/// <c>string name = await channel.SetValueAsync(SnmpV2Mib.SysName, "edge-9");</c> is one SET, awaited, typed by the
/// handle, answered with what the agent now holds.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="ISnmpChannel.SetAsync"/> streams the Response like every other verb, which makes it lazy: written as a
/// statement, <c>channel.SetAsync([...]);</c> enumerated nothing and so sent nothing, and the compiler said nothing
/// either. A SET is a deliberate act with one answer, so these await it.
/// </para>
/// <para>
/// The handle carries the object's syntax, so the value goes onto the wire as that syntax: a
/// <see cref="System.Net.NetworkInformation.PhysicalAddress"/> as its octets, an enum as its number, a
/// <c>[Flags]</c> enum as BITS (<see cref="MibValues.Write"/>). On a channel only, never a scope: a write to every
/// target a scope holds is one a caller must spell out.
/// </para>
/// </remarks>
public static class SnmpTypedWrites
{
    /// <summary>Write a scalar, and answer what the agent now holds.</summary>
    /// <typeparam name="T">The scalar's type.</typeparam>
    /// <param name="channel">The channel to write through.</param>
    /// <param name="scalar">The scalar.</param>
    /// <param name="value">The value to write.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    /// <exception cref="SnmpException">The agent refused the write (an error-status), or did not answer.</exception>
    public static ValueTask<T> SetValueAsync<T>(this ISnmpChannel channel, MibScalar<T> scalar, T value, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scalar);
        return WriteAsync(channel, $"{scalar.Name}.0", scalar.Instance.ToOid(), scalar.Syntax, value, cancellationToken);
    }

    /// <summary>Write one cell of a table, and answer what the agent now holds.</summary>
    /// <typeparam name="TRow">The row type.</typeparam>
    /// <typeparam name="T">The column's type.</typeparam>
    /// <param name="channel">The channel to write through.</param>
    /// <param name="column">The column.</param>
    /// <param name="index">The row's INDEX.</param>
    /// <param name="value">The value to write.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    /// <exception cref="SnmpException">The agent refused the write (an error-status), or did not answer.</exception>
    public static ValueTask<T> SetValueAsync<TRow, T>(this ISnmpChannel channel, MibColumn<TRow, T> column, Oid index, T value, CancellationToken cancellationToken = default)
        where TRow : IMibRow<TRow>
    {
        ArgumentNullException.ThrowIfNull(column);
        return WriteAsync(channel, $"{column.Name}.{index}", column.Instance(index).ToOid(), column.Syntax, value, cancellationToken);
    }

    /// <summary>Write one cell of a table, its row named by its typed key, and answer what the agent now holds.</summary>
    /// <typeparam name="TRow">The row type.</typeparam>
    /// <typeparam name="T">The column's type.</typeparam>
    /// <param name="channel">The channel to write through.</param>
    /// <param name="column">The column.</param>
    /// <param name="key">The row's key, as the row type's <c>Key(...)</c> builds it.</param>
    /// <param name="value">The value to write.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    /// <exception cref="SnmpException">The agent refused the write (an error-status), or did not answer.</exception>
    public static ValueTask<T> SetValueAsync<TRow, T>(this ISnmpChannel channel, MibColumn<TRow, T> column, MibRowKey<TRow> key, T value, CancellationToken cancellationToken = default)
        where TRow : IMibRow<TRow>
        => channel.SetValueAsync(column, key.Index, value, cancellationToken);

    private static async ValueTask<T> WriteAsync<T>(ISnmpChannel channel, string name, Oid instance, SmiType? syntax, T value, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(channel);
        SnmpValue wire = MibValues.Write(value, syntax)
            ?? throw new ArgumentNullException(nameof(value), $"{name}: nothing to write; a SET carries a value, and an agent holds no null");

        SnmpVariableSample? answer = null;
        await foreach (SnmpVariableSample sample in channel.SetAsync([new Varbind(instance, wire)], cancellationToken).ConfigureAwait(false))
            answer ??= sample;

        return answer switch
        {
            null => throw new SnmpProtocolException($"{name} was not answered at all; a SET's Response carries each binding it wrote (RFC 3416 §4.2.5)"),
            { Value.IsException: true } => throw new SnmpNoSuchObjectException(name, instance, answer.Value.Type),
            _ => answer.Value.As<T>(),
        };
    }
}
