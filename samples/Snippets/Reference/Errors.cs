// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom;
using Fathom.Snmp;

namespace Snippets.Reference;

// docfx/articles/reference/errors.md: one base to filter on, the specific type for the cause.
internal static class Errors
{
    public static async Task FilteringAsync(ISnmpChannel channel)
    {
        #region errors-filtering
        try
        {
            SnmpVariableSet read = await channel.ReadAsync(["sysName"]);
        }
        catch (SnmpUnreachableException unreachable)
        {
            // the one thing every caller filters on: this target is not answering
            Console.WriteLine($"{unreachable.EndPoint}: {unreachable.Reason}");   // 10.0.0.1:161: NoAnswer
        }
        catch (SnmpErrorException error)
        {
            Console.WriteLine($"the agent said {error.ErrorStatus} at varbind {error.ErrorIndex}");   // an SnmpErrorStatus by name: NoSuchName, TooBig, ...
        }
        #endregion
    }
}
