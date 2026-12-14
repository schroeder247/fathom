// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Collections.Frozen;

namespace Fathom.Snmp;

/// <summary>
/// The usmStats group (RFC 3414 §5, <c>usmStats = 1.3.6.1.6.3.15.1.1</c>): the six counters a USM Report
/// PDU names, one instance OID each. Shared by both sides — the engine counts and reports them, the channel
/// reads which one came back and says so in its exception.
/// </summary>
public static class UsmStats
{
    /// <summary>usmStatsUnsupportedSecLevels.0 — RFC 3414 §3.2 step 5: a securityLevel the user does not support.</summary>
    public static readonly Oid UnsupportedSecLevels = Oid.Parse("1.3.6.1.6.3.15.1.1.1.0");
    /// <summary>usmStatsNotInTimeWindows.0 — §3.2 step 7: an authenticated message outside the timeliness window.</summary>
    public static readonly Oid NotInTimeWindows = Oid.Parse("1.3.6.1.6.3.15.1.1.2.0");
    /// <summary>usmStatsUnknownUserNames.0 — §3.2 step 4: the engine ID matched but the user is unknown.</summary>
    public static readonly Oid UnknownUserNames = Oid.Parse("1.3.6.1.6.3.15.1.1.3.0");
    /// <summary>usmStatsUnknownEngineIDs.0 — §3.2 step 3: engine-ID discovery, or a stale manager.</summary>
    public static readonly Oid UnknownEngineIds = Oid.Parse("1.3.6.1.6.3.15.1.1.4.0");
    /// <summary>usmStatsWrongDigests.0 — §3.2 step 6: the HMAC did not verify.</summary>
    public static readonly Oid WrongDigests = Oid.Parse("1.3.6.1.6.3.15.1.1.5.0");
    /// <summary>usmStatsDecryptionErrors.0 — §3.2 step 8: the payload did not decrypt.</summary>
    public static readonly Oid DecryptionErrors = Oid.Parse("1.3.6.1.6.3.15.1.1.6.0");

    // The table IS the group: name lookups are a FrozenDictionary over it, not a switch that forgets a row.
    private static readonly FrozenDictionary<Oid, string> Names = new Dictionary<Oid, string>
    {
        [UnsupportedSecLevels] = "usmStatsUnsupportedSecLevels",
        [NotInTimeWindows] = "usmStatsNotInTimeWindows",
        [UnknownUserNames] = "usmStatsUnknownUserNames",
        [UnknownEngineIds] = "usmStatsUnknownEngineIDs",
        [WrongDigests] = "usmStatsWrongDigests",
        [DecryptionErrors] = "usmStatsDecryptionErrors",
    }.ToFrozenDictionary();

    /// <summary>The RFC 3414 name of a usmStats instance, or null for an OID outside the group.</summary>
    public static string? NameOf(Oid oid) => Names.GetValueOrDefault(oid);

    /// <summary>
    /// Whether a Report naming this counter is the authoritative engine's final word on the exchange — a
    /// credential or key failure no resynchronization can repair, as opposed to the two Reports that ask
    /// the manager to learn something (the engine ID, or its clock) and try again.
    /// </summary>
    public static bool IsCredentialFailure(Oid oid)
        => oid == UnknownUserNames || oid == WrongDigests || oid == UnsupportedSecLevels || oid == DecryptionErrors;
}
