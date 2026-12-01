// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Management.Automation;
using Fathom.Snmp;

namespace Fathom.PowerShell;

/// <summary>
/// <b>A sample as the shell shows it: the same record, its value reading the way its MIB says.</b>
/// </summary>
/// <remarks>
/// <para>
/// The SDK's sample keeps its value typed, and that is right: <c>[long]$s.Value</c>, <c>$s.Value.Type</c> and
/// <c>$s.Value.As[long]()</c> are what a script computes with. But the shell prints a property by its
/// <c>ToString()</c>, and a bare <see cref="SnmpValue"/> does not know its definition, so a MAC address went
/// to the screen and to <c>Export-Csv</c> as <c>0x001A2B…</c> while <c>Get-SnmpTable</c> printed the same
/// object as <c>00:1A:2B:…</c> (L1).
/// </para>
/// <para>
/// So the sample is emitted as itself, with its <c>Value</c> shadowed by the same value wrapped once in a
/// <see cref="PSObject"/> that prints by <see cref="SnmpMib.Format(SnmpVariableSample)"/> — the rule the CLI
/// and the table view use. Every cast and member still reaches the <see cref="SnmpValue"/> beneath, because
/// that is what a <see cref="PSObject"/> is for.
/// </para>
/// </remarks>
internal static class SnmpSampleView
{
    /// <summary>The sample, ready for the shell: a failure prints as what happened, never as the NULL its value holds.</summary>
    /// <param name="sample">What the device answered, or why it could not (PHILOSOPHY-APPLIED §5.9ai).</param>
    /// <param name="mib">The MIB its value renders through.</param>
    public static PSObject From(SnmpVariableSample sample, SnmpMib mib)
    {
        ArgumentNullException.ThrowIfNull(sample);
        ArgumentNullException.ThrowIfNull(mib);
        var view = new PSObject(sample);
        string text = sample.Failure is { } failure ? $"failed: {failure.Message}" : mib.Format(sample);
        view.Properties.Add(new PSNoteProperty(nameof(SnmpVariableSample.Value), new Rendered(sample.Value, text)));
        view.Properties.Add(new PSNoteProperty(nameof(SnmpVariableSample.Text), text));   // the context's MIB names an OID value too
        return view;
    }

    /// <summary>
    /// A value that prints as its MIB renders it — to whoever calls <see cref="object.ToString()"/>: the
    /// formatter, <c>Export-Csv</c>, <c>ConvertTo-Csv</c> — and is the value for everything else. The shell's
    /// own string conversion (<c>"$($s.Value)"</c>, <c>[string]</c>) reaches the value beneath and keeps its
    /// natural text, as it always has.
    /// </summary>
    private sealed class Rendered(SnmpValue value, string text) : PSObject(value)
    {
        public override string ToString() => text;
    }
}
