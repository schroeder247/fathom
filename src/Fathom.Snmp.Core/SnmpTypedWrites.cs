// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>Writing an object whose type the build already knows</b>, the inverse of <see cref="SnmpTypedReads"/>:
/// <c>string name = await channel.SetAsync(SnmpV2Mib.SysName, "edge-9");</c> is one SET, awaited, typed by the
/// handle, answered with the value in the SET response.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="ISnmpWritable.SetAsync"/> streams the Response like every other verb, which makes it lazy: written as a
/// statement, <c>channel.SetAsync([...]);</c> enumerated nothing and so sent nothing, and the compiler said nothing
/// either. A SET is a deliberate act with one answer, so these await it.
/// </para>
/// <para>
/// The handle carries the object's syntax, so the value goes onto the wire as that syntax: a
/// <see cref="System.Net.NetworkInformation.PhysicalAddress"/> as its octets, an enum as its number, a
/// <c>[Flags]</c> enum as BITS (<see cref="MibValues.Write"/>). These answer one device's value. A scope or an
/// environment writes every device beneath it and answers one value per device, by name.
/// </para>
/// </remarks>
public static class SnmpTypedWrites
{
    /// <summary>Write a scalar, and answer the value in the SET response.</summary>
    /// <typeparam name="T">The scalar's type.</typeparam>
    /// <param name="device">What to write: a channel, a module client, a target, a branch.</param>
    /// <param name="scalar">The scalar.</param>
    /// <param name="value">The value to write.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    /// <exception cref="SnmpException">The agent refused the write (an error-status), or did not answer.</exception>
    public static ValueTask<T> SetAsync<T>(this ISnmpWritable device, MibScalar<T> scalar, T value, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scalar);
        return WriteAsync(device, $"{scalar.Name}.0", scalar.Instance.ToOid(), scalar.Syntax, value, cancellationToken);
    }

    /// <summary>Write one cell of a table, and answer the value in the SET response.</summary>
    /// <typeparam name="TRow">The row type.</typeparam>
    /// <typeparam name="T">The column's type.</typeparam>
    /// <param name="device">What to write: a channel, a module client, a target, a branch.</param>
    /// <param name="column">The column.</param>
    /// <param name="index">The row's INDEX.</param>
    /// <param name="value">The value to write.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    /// <exception cref="SnmpException">The agent refused the write (an error-status), or did not answer.</exception>
    public static ValueTask<T> SetAsync<TRow, T>(this ISnmpWritable device, MibColumn<TRow, T> column, Oid index, T value, CancellationToken cancellationToken = default)
        where TRow : IMibRow<TRow>
    {
        ArgumentNullException.ThrowIfNull(column);
        return WriteAsync(device, $"{column.Name}.{index}", column.Instance(index).ToOid(), column.Syntax, value, cancellationToken);
    }

    /// <summary>Write one cell of a table, its row named by its typed key, and answer the value in the SET response.</summary>
    /// <typeparam name="TRow">The row type.</typeparam>
    /// <typeparam name="T">The column's type.</typeparam>
    /// <param name="device">What to write: a channel, a module client, a target, a branch.</param>
    /// <param name="column">The column.</param>
    /// <param name="key">The row's key, as the row type's <c>Key(...)</c> builds it.</param>
    /// <param name="value">The value to write.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    /// <exception cref="SnmpException">The agent refused the write (an error-status), or did not answer.</exception>
    public static ValueTask<T> SetAsync<TRow, T>(this ISnmpWritable device, MibColumn<TRow, T> column, MibRowKey<TRow> key, T value, CancellationToken cancellationToken = default)
        where TRow : IMibRow<TRow>
        => device.SetAsync(column, key.Index, value, cancellationToken);

    private static async ValueTask<T> WriteAsync<T>(ISnmpWritable device, string name, Oid instance, SmiType? syntax, T value, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        if (device is ISnmpFanOut { Devices: > 1 and var devices })
            throw new InvalidOperationException(
                $"{name}: this write answers one device's value, but it would reach {devices} devices, so nothing was sent. "
                + "Hold it as an IFathomScope for one answer per device, or write one target.");
        Varbind binding = Binding(name, instance, syntax, value);

        SnmpVariableSample? answer = null;
        await foreach (SnmpVariableSample sample in device.SetAsync([binding], cancellationToken).ConfigureAwait(false))
            answer ??= sample;

        return Answered<T>(name, instance, answer);
    }

    /// <summary>The binding a typed write sends: the value as the object's syntax.</summary>
    internal static Varbind Binding<T>(string name, Oid instance, SmiType? syntax, T value)
        => new(instance, MibValues.Write(value, syntax)
            ?? throw new ArgumentNullException(nameof(value), $"{name}: nothing to write; a SET carries a value, and an agent holds no null"));

    /// <summary>What one device answered to a typed write, as the value; its failure thrown.</summary>
    internal static T Answered<T>(string name, Oid instance, SnmpVariableSample? answer)
    {
        if (answer?.Failure is { } failure) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
        return answer switch
        {
            null => throw new SnmpProtocolException($"{name} was not answered at all; a SET's Response carries each binding it wrote (RFC 3416 §4.2.5)"),
            { Value.IsException: true } => throw new SnmpNoSuchObjectException(name, instance, answer.Value.Type),
            _ => answer.Value.As<T>(),
        };
    }
}
