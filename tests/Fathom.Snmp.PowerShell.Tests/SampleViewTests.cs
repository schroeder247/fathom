// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Management.Automation;
using Fathom.Snmp;
using Xunit;

namespace Fathom.PowerShell.Tests;

/// <summary>
/// <b>A failure in the shell reads as one.</b> A sample whose read failed is an object in the pipeline like any other --
/// a script keeps or drops it with <c>Where-Object Failure</c> -- and it prints as what happened, never as the NULL its
/// value holds (PHILOSOPHY-APPLIED §5.9ai).
/// </summary>
public sealed class SampleViewTests
{
    [Fact]
    public void A_failure_prints_as_what_happened_and_keeps_its_reason()
    {
        SnmpVariableSample failed = SnmpVariableSample.FromFailure(Oid.Parse("1.3.6.1.2.1.1.5.0"), new SnmpUnreachableException("silent"), DateTimeOffset.UnixEpoch) with { Target = "dark-1" };

        var view = new PSObject(failed);

        Assert.Equal("failed: silent", SnmpSampleView.Text(view));
        Assert.Null(SnmpSampleView.Value(view));                                        // nothing was read, so there is nothing to compare
        Assert.IsType<SnmpUnreachableException>(failed.Failure);
    }
}
