// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
namespace Fathom.Mib.Runtime.Tests;

/// <summary>What the tests of the compiled MIB caches share.</summary>
internal static class MibCaches
{
    /// <summary>
    /// The collection every test of the caches shares, so they run one at a time: they share this process's caches
    /// (<see cref="TestFolder.MibsHome"/>), its signing keys and <see cref="MibAssemblyCompiler.Compiles"/>, which a test
    /// counts to prove a cache hit.
    /// </summary>
    public const string Collection = "mib caches";
}
