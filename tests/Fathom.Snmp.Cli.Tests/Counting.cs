// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;

namespace Fathom.Cli.Tests;

/// <summary>An agent that answers as the one it wraps and counts the requests it was handed: how a test knows what a command asked.</summary>
internal sealed class Counting(ISnmpAgent inner) : ISnmpAgent
{
    private int _requests;

    /// <summary>How many requests have arrived.</summary>
    public int Requests => Volatile.Read(ref _requests);

    public ValueTask<SnmpMessage?> HandleAsync(SnmpMessage request, SnmpRequestContext context, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _requests);
        return inner.HandleAsync(request, context, cancellationToken);
    }
}
