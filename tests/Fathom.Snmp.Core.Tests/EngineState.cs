// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Runtime.CompilerServices;

namespace Fathom.Core.Tests;

/// <summary>
/// Every engine this process starts under a configured <c>EngineId</c> keeps its boots count under one
/// temporary root, never in the account's own state: the default state file follows <c>STATE_DIRECTORY</c>,
/// set before any test runs.
/// </summary>
internal static class EngineState
{
    public static string Home { get; } = Directory.CreateTempSubdirectory("fathom-state-").FullName;

    [ModuleInitializer]
    internal static void Isolate() => Environment.SetEnvironmentVariable("STATE_DIRECTORY", Home);
}
