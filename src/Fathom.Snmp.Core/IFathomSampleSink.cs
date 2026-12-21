// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0

namespace Fathom;

/// <summary>
/// <b>Anything a stream of samples can be pushed into.</b> The mirror of <c>IFathomPollable</c>: a
/// pollable yields a stream, a sink takes one. A store keeps what it is given; a twin keeps the latest of
/// each object and answers as a device would. Feeding a sink a whole stream is
/// <c>FathomSinks.WriteAsync</c>.
/// </summary>
public interface IFathomSampleSink
{
    /// <summary>Take one sample.</summary>
    /// <param name="sample">The sample.</param>
    /// <param name="cancellationToken">Stops the write.</param>
    ValueTask WriteAsync(SnmpVariableSample sample, CancellationToken cancellationToken = default);
}
