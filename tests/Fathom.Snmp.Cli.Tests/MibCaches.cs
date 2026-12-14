// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Runtime.CompilerServices;

namespace Fathom.Cli.Tests;

/// <summary>
/// The MIB caches this test process writes: a temporary root, never the developer's own. The CLI composes with a MIB
/// compiler, so a command whose configuration names MIB text compiles it into a cache -- this one.
/// </summary>
internal static class MibCaches
{
    /// <summary>Where both caches are, for this process.</summary>
    public static string Home { get; } = Directory.CreateTempSubdirectory("fathom-cli-mibs-").FullName;

    [ModuleInitializer]
    internal static void Isolate() => Environment.SetEnvironmentVariable("FATHOM_MIBS_HOME", Home);
}
