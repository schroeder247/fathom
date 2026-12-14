// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0

namespace Fathom;

/// <summary>What every sink can do because it can take one sample.</summary>
public static class FathomSinks
{
    /// <summary>Push a whole stream into the sink, until the stream ends or the token stops it.</summary>
    /// <param name="sink">Where the samples go.</param>
    /// <param name="samples">The stream — a plane, a monitor, a replay, anything LINQ made of one.</param>
    /// <param name="cancellationToken">Stops the feed; what was taken stays taken.</param>
    public static async Task WriteAsync(
        this IFathomSampleSink sink, IAsyncEnumerable<SnmpVariableSample> samples, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sink);
        ArgumentNullException.ThrowIfNull(samples);
        await foreach (SnmpVariableSample sample in samples.WithCancellation(cancellationToken).ConfigureAwait(false))
            await sink.WriteAsync(sample, cancellationToken).ConfigureAwait(false);
    }
}
