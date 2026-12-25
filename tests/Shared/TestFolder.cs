// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Runtime.CompilerServices;

namespace Fathom;

/// <summary>
/// <b>Where a test process writes</b>: folders under one temporary root of its own, gone when the process is, and never
/// the state or the caches of the account that runs the suite. Linked into every test project
/// (tests/Directory.Build.props).
/// </summary>
/// <remarks>
/// Two places are found through the environment, so both are moved before any test runs: the boots count of an engine under
/// a configured <c>EngineId</c> follows <c>STATE_DIRECTORY</c>, and the compiled MIB caches <c>FATHOM_MIBS_HOME</c>.
/// </remarks>
internal static class TestFolder
{
    private static readonly string s_root = Directory.CreateTempSubdirectory("fathom-tests-").FullName;

    /// <summary>Where both MIB caches are, for this process.</summary>
    public static string MibsHome { get; } = Path.Combine(s_root, "mibs");

    /// <summary>A new, empty folder. A test may delete it, and need not.</summary>
    /// <param name="name">What it is for; its name starts with this.</param>
    public static string Create(string name)
    {
        string folder = Path.Combine(s_root, $"{name}-{Guid.NewGuid():N}");
        return Directory.CreateDirectory(folder).FullName;
    }

    [ModuleInitializer]
    internal static void Isolate()
    {
        Environment.SetEnvironmentVariable("STATE_DIRECTORY", Path.Combine(s_root, "state"));
        Environment.SetEnvironmentVariable("FATHOM_MIBS_HOME", MibsHome);
        AppDomain.CurrentDomain.ProcessExit += static (_, _) =>
        {
            try
            {
                Directory.Delete(s_root, recursive: true);
            }
            catch (Exception held) when (held is IOException or UnauthorizedAccessException)
            {
                // Windows does not delete a compiled MIB assembly this process has loaded; the rest is gone.
            }
        };
    }
}
