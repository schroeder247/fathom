// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Runtime.CompilerServices;

namespace Fathom.PowerShell.Tests;

/// <summary>
/// Every MIB this process compiles — Import-SnmpMib in a test or a documentation example — goes under one temporary
/// root, never the user's own cache: the caches follow <c>FATHOM_MIBS_HOME</c>, set before any test runs.
/// </summary>
internal static class MibCaches
{
    public static string Home { get; } = Directory.CreateTempSubdirectory("fathom-mibs-home-").FullName;

    [ModuleInitializer]
    internal static void Isolate() => Environment.SetEnvironmentVariable("FATHOM_MIBS_HOME", Home);
}
