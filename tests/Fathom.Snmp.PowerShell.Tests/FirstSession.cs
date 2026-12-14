// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Management.Automation.Runspaces;
using Xunit;

[assembly: AssemblyFixture(typeof(Fathom.PowerShell.Tests.FirstSession))]

namespace Fathom.PowerShell.Tests;

/// <summary>
/// <b>The process's first session is built alone, as <c>pwsh</c> builds its own.</b>
/// </summary>
/// <remarks>
/// <para>
/// PowerShell reads an assembly's cmdlets and providers once per process and caches them in two dictionaries, the
/// cmdlets first and the providers after (<c>PSSnapInHelpers.AnalyzePSSnapInAssembly</c>, 7.6.5 and master). A
/// session built while that first reading is between the two writes finds the cmdlets cached and the providers not,
/// and is handed the cmdlets with no providers at all: <see cref="InitialSessionState.CreateDefault"/> returned a
/// state with no FileSystem, Alias, Environment, Function or Variable provider, its runspace had no <c>/</c> drive,
/// and <c>Import-SnmpMib -Path /…</c> failed with "Cannot find drive. A drive with the name '/' does not exist." on
/// macOS CI. A probe that opens runspaces from twelve threads at once lost the providers in one process in about two
/// hundred. Importing the module is the same reading of <c>Fathom.Snmp.PowerShell.dll</c>, so a session could equally have
/// had the Fathom cmdlets without the Fathom provider and its drive.
/// </para>
/// <para>
/// <c>pwsh</c> never meets this, because it builds its first session on one thread. These tests build theirs from
/// parallel xUnit workers, so this fixture builds and opens one, with the module, before any test runs; every session
/// after it reads both dictionaries complete.
/// </para>
/// </remarks>
public sealed class FirstSession
{
    /// <summary>Build and open one session with the module, so PowerShell's reading of both assemblies is cached whole.</summary>
    public FirstSession()
    {
        InitialSessionState state = InitialSessionState.CreateDefault();
        state.ImportPSModule(Path.Combine(Path.GetDirectoryName(typeof(GetSnmpValueCommand).Assembly.Location)!, "Fathom.Snmp.psd1"));   // as Import-Module loads it: the manifest, with its types and format files
        using Runspace runspace = RunspaceFactory.CreateRunspace(state);
        runspace.Open();
    }
}
