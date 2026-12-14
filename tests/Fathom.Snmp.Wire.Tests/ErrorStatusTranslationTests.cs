// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Xunit;

namespace Fathom.Wire.Tests;

/// <summary>
/// <b>RFC 3584 §4.3's table, written out.</b> An SNMPv1 manager can name six error statuses; SNMPv2 defines
/// nineteen. A proxy or a dual-version agent must fold the wider set into the narrower one, and the RFC
/// specifies the fold exactly rather than leaving it to judgement — a v1 manager that receives
/// <c>notWritable(17)</c> cannot decode it.
/// <para>
/// Fathom applies this fold in the codec, on the way to the wire (`Codec.cs:278`), which is the right place:
/// no agent or decorator can leak a wider status past it. But <c>SnmpErrorStatus.ToVersion1</c> and
/// <c>ForVersion</c> have <b>zero references in test source</b>, and mutation confirms it — removing
/// <c>notWritable</c> from the fold breaks nothing. This states the whole table so no row can drift alone.
/// </para>
/// <para>Defect ids A9 and H14 (September 2026 review).</para>
/// </summary>
public class ErrorStatusTranslationTests
{
    /// <summary>
    /// The mapping exactly as RFC 3584 §4.3 tabulates it: v2 error-status on the left, the v1 status a
    /// version-1 manager receives on the right.
    /// </summary>
    [Theory]
    // RFC 1157's own six pass through unchanged.
    [InlineData(0, 0)]      // noError
    [InlineData(1, 1)]      // tooBig
    [InlineData(2, 2)]      // noSuchName
    [InlineData(3, 3)]      // badValue
    [InlineData(4, 4)]      // readOnly
    [InlineData(5, 5)]      // genErr
    // "the object is not there, or not yours" folds to noSuchName.
    [InlineData(6, 2)]      // noAccess
    [InlineData(11, 2)]     // noCreation
    [InlineData(16, 2)]     // authorizationError
    [InlineData(17, 2)]     // notWritable
    [InlineData(18, 2)]     // inconsistentName
    // "the value is wrong" folds to badValue.
    [InlineData(7, 3)]      // wrongType
    [InlineData(8, 3)]      // wrongLength
    [InlineData(9, 3)]      // wrongEncoding
    [InlineData(10, 3)]     // wrongValue
    [InlineData(12, 3)]     // inconsistentValue -- a value error, not a naming error
    // "something went wrong at the agent" folds to genErr.
    [InlineData(13, 5)]     // resourceUnavailable
    [InlineData(14, 5)]     // commitFailed
    [InlineData(15, 5)]     // undoFailed
    public void A_v2_error_status_folds_to_the_v1_status_RFC_3584_names(int version2, int version1)
    {
        Assert.Equal((SnmpErrorStatus)version1, ((SnmpErrorStatus)version2).ToVersion1());
    }

    /// <summary>
    /// The property the table exists to guarantee, stated independently of the table: whatever an agent
    /// answers, a v1 manager never receives a status it cannot name. If a row is ever added to the SNMPv2 set
    /// and not to the fold, this fails without anyone having to remember to extend the theory above.
    /// </summary>
    [Theory]
    [InlineData(19)]
    [InlineData(42)]
    [InlineData(int.MaxValue)]
    public void An_unknown_status_still_folds_into_the_set_a_v1_manager_can_name(int unknown)
    {
        Assert.InRange(((SnmpErrorStatus)unknown).ToVersion1(), SnmpErrorStatus.NoError, SnmpErrorStatus.GenErr);
    }
}
