// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
namespace Fathom;

/// <summary>
/// The guard on every verb that folds a read into <b>one</b> answer — a set, a table, a value, a row.
/// </summary>
/// <remarks>
/// Those verbs are extensions on <see cref="ISnmpQueryable"/>, which a scope answers too, so a scope's read
/// reached them with every target's samples in one stream. Folded into one answer, the last target to write
/// an OID won, rows from different devices merged by INDEX, and a value came from whichever device answered
/// first — a wrong answer that looked like a right one. A read that reached more than one target is refused
/// instead, naming the targets, so the caller reads one of them or asks for one answer per target.
/// </remarks>
internal static class SnmpSingleTarget
{
    /// <summary>
    /// Refuse <paramref name="samples"/> when they came from more than one target, and throw the failure of the one they
    /// came from when its read failed: a fold of one target's answer is request and reply, as a read of the target itself
    /// is, so a failure's NULL is never bound as a value (PHILOSOPHY-APPLIED §7.3).
    /// </summary>
    /// <param name="samples">What the read returned.</param>
    /// <param name="verb">The verb folding them, for the message.</param>
    /// <exception cref="InvalidOperationException">The samples carry two or more target stamps.</exception>
    public static void Ensure(IEnumerable<SnmpVariableSample> samples, string verb)
    {
        string? first = null;
        Exception? failed = null;
        foreach (SnmpVariableSample sample in samples)
        {
            failed ??= sample.Failure;
            if (sample.Target is not { } target) continue;
            if (first is null)
            {
                first = target;
                continue;
            }

            if (!string.Equals(first, target, StringComparison.Ordinal))
                throw new InvalidOperationException(
                    $"{verb} folds one target's answer, but this read reached '{first}' and '{target}'. " +
                    $"Read one target (Targets[\"{first}\"]); a scope's own SnapshotAsync and ReadAsync answer one set per target.");
        }

        if (failed is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failed);
    }
}
