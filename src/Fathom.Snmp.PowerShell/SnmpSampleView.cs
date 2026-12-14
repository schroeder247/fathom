// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using Fathom.Snmp;

namespace Fathom.PowerShell;

/// <summary>
/// <b>A sample as the shell reads it: the same record, with the value an operator compares.</b> The getters of
/// the members <c>Fathom.types.ps1xml</c> gives <see cref="SnmpVariableSample"/>.
/// </summary>
/// <remarks>
/// <para>
/// The SDK's sample carries the wire value, an <see cref="SnmpValue"/>, and that is right for C#: a program asks
/// it <c>As&lt;T&gt;()</c>. At a prompt it is the wrong thing to hand over. The shell compares, sorts, sums and
/// multiplies with its own operators, and they do not reach inside a tagged union:
/// <c>Where-Object Value -eq 'core-1'</c> matched nothing, <c>-gt 1000</c> failed as "not IComparable",
/// <c>Measure-Object Value -Sum</c> as "not numeric", and <c>$s.Value * 8</c> for want of an operator -- while
/// <c>Get-SnmpTable</c> answered the same object as a number, a label or a <see cref="TimeSpan"/>, and every one of
/// those worked on it.
/// </para>
/// <para>
/// So in the shell a sample's <c>Value</c> is what a table's cell is, by the one rule both use
/// (<see cref="SnmpRowView.Plain"/>): a counter or gauge as a number, an enumerated INTEGER as its label,
/// TimeTicks as a <see cref="TimeSpan"/>, anything else as its MIB renders it, and <see langword="null"/> where
/// the agent says there is nothing or the read failed. <c>Text</c> is that value as the screen shows it, and
/// <c>Raw</c> is the wire value for the script that asks what the agent sent (<c>$s.Raw.Type</c>,
/// <c>$s.Raw.IsException</c>, <c>$s.Raw.As[long]()</c>).
/// </para>
/// <para>
/// They are members of the type, not of each object a cmdlet writes: the shell's extended type system puts a
/// member a types file declares in front of the .NET property of the same name, wherever the object came from.
/// So a sample a cmdlet emitted, one read from the context's plane and one a script made with the SDK all compare
/// the same way, and the object is the SDK's own record throughout (applied §5.9t: the module adapts to the shell,
/// the SDK does not). An earlier form wrapped each emitted sample's value in an object that printed as its
/// rendering; it printed right and compared wrong, and only on the samples a cmdlet had touched.
/// </para>
/// </remarks>
public static class SnmpSampleView
{
    /// <summary>The value as an operator compares it: <c>Value</c> in the shell.</summary>
    /// <param name="sample">The sample, as the shell holds it.</param>
    public static object? Value(PSObject sample)
    {
        SnmpVariableSample read = Sample(sample);
        return read.Failure is null ? SnmpRowView.Plain(read.Value, Definition(read), Mib) : null;
    }

    /// <summary>The value as the screen shows it, or what went wrong: <c>Text</c> in the shell.</summary>
    /// <param name="sample">The sample, as the shell holds it.</param>
    public static string Text(PSObject sample)
    {
        SnmpVariableSample read = Sample(sample);
        return read.Failure is { } failure ? $"failed: {failure.Message}" : Mib.Format(read.Value, Definition(read));
    }

    /// <summary>The wire value, typed as the agent sent it: <c>Raw</c> in the shell.</summary>
    /// <param name="sample">The sample, as the shell holds it.</param>
    public static SnmpValue Raw(PSObject sample) => Sample(sample).Value;

    /// <summary>
    /// The object a sample read, as a view names it: a scalar by its bare name (<c>sysName</c>, its one instance being
    /// <c>.0</c>), anything else with its instance (<c>ifDescr.2</c>). <c>Object.Name</c> keeps the instance.
    /// </summary>
    /// <param name="sample">The sample, as the shell holds it.</param>
    public static string ObjectName(PSObject sample)
    {
        SnmpVariableSample read = Sample(sample);
        return Definition(read) is { } definition && definition.IsScalarInstance(read.Object.Oid) ? definition.Name : read.Object.Name;
    }

    /// <summary>A variable of a set — a recording, a snapshot — named as a sample's object is: a scalar bare.</summary>
    /// <param name="entry">The variable.</param>
    public static string EntryName(SnmpVariableEntry entry) => Named(Mib, entry.Oid, entry.Name);

    /// <summary>
    /// What is at an OID as a person reads it: a scalar's one instance by the scalar's name (<c>sysName</c>,
    /// <c>sysUpTime</c>), anything else by <paramref name="name"/>, its name with its instance.
    /// </summary>
    internal static string Named(SnmpMib mib, Oid oid, string name)
        => oid.Count > 1 && oid.Arcs[^1] == 0 && mib.Find(new Oid(oid.Arcs[..^1].ToArray())) is { } scalar && scalar.IsScalarInstance(oid) ? scalar.Name : name;

    private static SnmpVariableSample Sample(PSObject sample)
    {
        ArgumentNullException.ThrowIfNull(sample);
        return (SnmpVariableSample)sample.BaseObject;
    }

    // The session's MIB names what a sample does not carry: an OID value, and the definition of a sample read
    // before its module was loaded. A member read where there is no runspace (a test, a host's own thread) has
    // the built-in MIB.
    private static SnmpMib Mib => Runspace.DefaultRunspace is { } runspace ? FathomContexts.Current(runspace).Mib : SnmpMib.Default;

    private static MibNode? Definition(SnmpVariableSample sample)
        => sample.Definition ?? (sample.Object.IsResolved ? Mib.Find(sample.Object.Oid) : Mib.Find(sample.Object.Name));
}
