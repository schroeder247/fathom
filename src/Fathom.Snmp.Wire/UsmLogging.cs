// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.Logging;

namespace Fathom.Snmp;

/// <summary>
/// What a credential store has to say for itself. Source-generated, so a disabled level costs a branch —
/// and deliberately never carrying the credential, only the user it belonged to and why it was refused.
/// </summary>
internal static partial class UsmLog
{
    // 1109: 1107 was already V3Log's in Fathom.Snmp.Core. The collision was invisible to the uniqueness rule,
    // which reflects over one assembly, and is now held by UnwiredSweepTests across the whole SDK.
    [LoggerMessage(EventId = 1109, Level = LogLevel.Error, Message = "USM credential for user '{UserName}' could not be read and was skipped: {Reason}")]
    public static partial void UsmCredentialUnreadable(this ILogger logger, string userName, string reason);
}
