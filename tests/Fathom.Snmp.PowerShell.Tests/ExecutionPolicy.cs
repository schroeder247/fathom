// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Xunit;

[assembly: AssemblyFixture(typeof(Fathom.PowerShell.Tests.ExecutionPolicy))]

namespace Fathom.PowerShell.Tests;

/// <summary>
/// <b>The test host loads the module's own files, as <c>pwsh</c> would.</b>
/// </summary>
/// <remarks>
/// <para>
/// On Windows a process hosting the PowerShell SDK without a policy of its own runs under <c>Restricted</c>, which
/// refuses every script file -- including the module's <c>Fathom.types.ps1xml</c> -- with "running scripts is
/// disabled on this system". <c>pwsh</c> itself defaults to <c>RemoteSigned</c>, under which a module installed
/// from a local folder loads, so a user never meets this; the first Windows CI run of these tests did, 62 times.
/// </para>
/// <para>
/// <c>PSExecutionPolicyPreference</c> is PowerShell's process-scope policy
/// (https://learn.microsoft.com/powershell/module/microsoft.powershell.core/about/about_execution_policies): it
/// lasts as long as this test process and changes nothing on the machine. Linux and macOS do not enforce policy.
/// </para>
/// </remarks>
public sealed class ExecutionPolicy
{
    /// <summary>Let this process load the module's files, for as long as it runs.</summary>
    public ExecutionPolicy() => Environment.SetEnvironmentVariable("PSExecutionPolicyPreference", "Bypass");
}
