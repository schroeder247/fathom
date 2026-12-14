// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
namespace Fathom.Core.Tests;

/// <summary>
/// Where the repository is, for the tests that check a file rather than a type — the rendered event
/// catalogue, the rendered configuration schema, the MIB module the generator compiles.
/// </summary>
/// <remarks>
/// It was written out three times, identically down to the exception message, which is what the Census
/// audit calls a defect rather than a finding. Walked once and held, because the answer cannot change
/// while a test run lasts.
/// </remarks>
internal static class Repository
{
    /// <summary>The directory holding <c>Fathom.slnx</c>, found by walking up from the test binaries.</summary>
    internal static string Root { get; } = Find();

    private static string Find()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Fathom.slnx")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Fathom.slnx not found above the test directory");
    }
}
