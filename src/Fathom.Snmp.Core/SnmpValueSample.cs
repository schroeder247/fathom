// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0

namespace Fathom;

/// <summary>One scalar or cell as a watch read it: typed, timed, and stamped with where it came from.</summary>
/// <typeparam name="T">The object's type.</typeparam>
/// <param name="Value">What the device held.</param>
/// <param name="At">When it was read.</param>
public sealed record SnmpValueSample<T>(T Value, DateTimeOffset At)
{
    /// <summary>The target that produced it.</summary>
    public string? Target { get; init; }

    /// <summary>The scope it belongs to.</summary>
    public string? Scope { get; init; }

    /// <summary>The environment it belongs to.</summary>
    public string? Environment { get; init; }
}
