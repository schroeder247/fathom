// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>Reading an object whose type the build already knows.</b> A compiled MIB carries each object's syntax
/// (RFC 2578 §7.1), so a read of one needs no name, no cast and no runtime type check: the
/// <see cref="Oid{T}"/> the generator emits says what comes back, and the compiler says it.
/// </summary>
/// <remarks>
/// <para>
/// <c>Counter32 octets = await channel.GetAsync(IfMib.IfInOctets.Instance(3));</c>
/// </para>
/// <para>
/// Extensions rather than members, because <c>ISnmpQueryable</c> is implemented by every tier — the
/// channel, a target, a scope, the environment — and a typed read is a convenience over the one verb they
/// all already have, not a new thing any of them must know how to do (CONVENTIONS §1).
/// </para>
/// <para>
/// The strictness is inherited rather than restated. <see cref="SnmpValue.As{T}"/> routes the seven SMI
/// types through <c>SnmpValue.Read</c>, which refuses a value whose tag is not
/// the one asked for, and leaves a genuine conversion (an integer's text, TimeTicks as a duration)
/// alone. So a read of a Counter32 is checked and a read of a string converts, without
/// this file deciding anything.
/// </para>
/// </remarks>
public static class SnmpTypedReads
{
    /// <summary>
    /// Read one object, as the type its OID carries. <c>GetValue</c>, as <c>IConfiguration.GetValue&lt;T&gt;</c>
    /// is: <c>GetAsync</c> is the tree's verb and answers a stream at every level, so the typed one-value read
    /// takes the name that says it answers one value.
    /// </summary>
    /// <typeparam name="T">The type the value reads as.</typeparam>
    /// <param name="source">What to read — a channel, a target, a scope, the environment.</param>
    /// <param name="oid">The instance to read; a scalar's is <c>Instance()</c>, a column's <c>Instance(index)</c>.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    /// <exception cref="SnmpException">The object was not answered, or was answered as another syntax.</exception>
    public static async ValueTask<T> GetValueAsync<T>(
        this ISnmpQueryable source,
        Oid<T> oid,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);

        // Gathered whole rather than returning the first answer: on a scope, the first answer is whichever
        // device replied first, so every answer is needed to know there was only one.
        var samples = new List<SnmpVariableSample>();
        await foreach (SnmpVariableSample answer in
            source.GetAsync([new SnmpObjectReference(oid.ToString(), oid.ToOid())], cancellationToken).ConfigureAwait(false))
            samples.Add(answer);
        SnmpSingleTarget.Ensure(samples, nameof(GetValueAsync));

        foreach (SnmpVariableSample sample in samples)
        {
            // An exception varbind is the agent saying the object is not there (RFC 3416 §4.2.1). Reading it
            // as a value would answer 0 or "" for "absent", which is the silent wrong answer this whole
            // layer exists to refuse.
            if (sample.Value.IsException)
                throw new SnmpProtocolException($"{oid} is {sample.Value.Type}: the agent has no such value to read");

            return sample.Value.As<T>();
        }

        throw new SnmpProtocolException($"{oid} was not answered at all; a GET must carry a binding for each object asked for (RFC 3416 §4.2.1)");
    }

    /// <summary>
    /// Read one object if it is there — for a caller polling an object a device may not implement, where
    /// absence is ordinary rather than exceptional.
    /// </summary>
    /// <typeparam name="T">The type the value reads as.</typeparam>
    /// <param name="source">What to read.</param>
    /// <param name="oid">The instance to read.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    /// <returns>The value, or <see langword="null"/> when the agent has no such instance.</returns>
    public static async ValueTask<T?> GetValueOrDefaultAsync<T>(
        this ISnmpQueryable source,
        Oid<T> oid,
        CancellationToken cancellationToken = default)
        where T : struct
    {
        ArgumentNullException.ThrowIfNull(source);

        var samples = new List<SnmpVariableSample>();
        await foreach (SnmpVariableSample answer in
            source.GetAsync([new SnmpObjectReference(oid.ToString(), oid.ToOid())], cancellationToken).ConfigureAwait(false))
            samples.Add(answer);
        SnmpSingleTarget.Ensure(samples, nameof(GetValueOrDefaultAsync));

        return samples is [var sample, ..] && !sample.Value.IsException ? sample.Value.As<T>() : null;
    }
}
