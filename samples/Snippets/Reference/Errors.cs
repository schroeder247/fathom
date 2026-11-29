// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;

namespace Fathom.Samples.Snippets.Reference;

// docfx/articles/reference/errors.md: one base to filter on, the specific type for the cause.
internal static class Errors
{
    public static async Task FilteringAsync(ISnmpChannel channel)
    {
        #region errors-filtering
        try
        {
            SnmpVariableSet read = await channel.ReadAsync(["sysName.0"]);
        }
        catch (SnmpUnreachableException unreachable)
        {
            // the one thing every caller filters on: this target is not answering
            Console.WriteLine($"{unreachable.EndPoint}: no answer");
        }
        catch (SnmpErrorException error)
        {
            Console.WriteLine($"the agent said error-status {error.ErrorStatus} at varbind {error.ErrorIndex}");   // SnmpErrorStatus.NoSuchName, .TooBig, ...
        }
        #endregion
    }
}
