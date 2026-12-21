// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom;
using Fathom.Mibs;

namespace Snippets.Parts;

// docfx/articles/parts/03-typed-clients.md: a MIB module as a client, a view over a channel you keep.
internal static class TypedClients
{
    public static async Task SystemAsync(ISnmpChannel channel)
    {
        #region parts-client
        var system = new SnmpV2Mib.Client(channel);
        var interfaces = new IfMib.Client(channel);

        Console.WriteLine(await system.GetSysNameAsync());
        foreach ((int index, IfMib.IfEntry row) in await interfaces.GetIfTableAsync())
            Console.WriteLine($"{index}: {row.IfDescr} {row.IfOperStatus}");
        #endregion
    }

    public static async Task UntypedAsync(IfMib.Client interfaces)
    {
        #region parts-client-untyped
        await foreach (SnmpVariableSample sample in interfaces.WalkAsync("1.3.6.1.4.1.99999"))
            Console.WriteLine(sample);
        #endregion
    }
}
