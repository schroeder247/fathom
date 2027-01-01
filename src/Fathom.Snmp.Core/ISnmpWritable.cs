// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>Anything that can be written</b>, the other half of <see cref="ISnmpQueryable"/>: a channel, a module client, a
/// variable branch, a target, a scope, an environment. Where it is called says what it writes: a channel writes one device,
/// and a scope writes every device beneath it, as its reads read them.
/// </summary>
/// <remarks>
/// The typed write over it — <c>await core1.SetAsync(SnmpV2Mib.SysName, "edge-9")</c> — is <see cref="SnmpTypedWrites"/>.
/// </remarks>
public interface ISnmpWritable
{
    /// <summary>
    /// Send one SET when enumeration begins and stream its response bindings. Enumerating again may send another SET.
    /// A success echoes the submitted values. For example, TestAndIncr echoes 5 even when the agent stores 6.
    /// Issue a separate GET for a later observation of the device.
    /// </summary>
    /// <remarks>
    /// One SET per device, which RFC 3416 §4.2.5 makes atomic: every binding is applied there, or none is. One device's
    /// refusal is thrown. A level that holds several devices tries every one of them and answers a device that refused, or
    /// did not answer, as samples carrying <see cref="SnmpVariableSample.Failure"/>, stamped with the device's name; there is
    /// no atomicity across devices. A reader that stops early may stop writes that have not been sent.
    /// </remarks>
    /// <param name="values">The bindings to write.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    IAsyncEnumerable<SnmpVariableSample> SetAsync(
        IReadOnlyList<Varbind> values, CancellationToken cancellationToken = default);
}

/// <summary>How many devices a write on this source reaches, for the write that answers with one value.</summary>
internal interface ISnmpFanOut
{
    /// <summary>The devices beneath.</summary>
    int Devices { get; }
}
