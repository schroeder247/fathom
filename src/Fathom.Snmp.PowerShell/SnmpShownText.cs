// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections;
using System.Collections.Concurrent;
using System.Management.Automation;
using System.Reflection;
using Fathom.Snmp;

namespace Fathom.PowerShell;

/// <summary>
/// <b>What a device wrote, as the shell prints it.</b> A row's cells and a comparison's two sides are plain strings, and the
/// formatter writes a string as it is, so a cell with an escape sequence in it drove the terminal.
/// </summary>
/// <remarks>
/// A string holding a control character is given the member the formatter asks, <c>ToString</c>, answering
/// <see cref="SnmpText.Escape"/>. It is still that string: <c>-eq</c>, <c>[string]</c> and <c>ConvertTo-Json</c> have the
/// device's own text. Line breaks are text and stay: the formatter keeps them in their column. An object with
/// nothing to escape is not touched, which is nearly every object there is.
/// </remarks>
public static class SnmpShownText
{
    private static readonly PSCodeMethod Shown = new(nameof(ToString), typeof(SnmpShownText).GetMethod(nameof(ToString), [typeof(PSObject)])!);

    private static readonly ConcurrentDictionary<Type, PropertyInfo[]> TextOf = new();

    /// <summary>The object's text with its control characters escaped: the <c>ToString</c> member itself.</summary>
    /// <param name="shown">The object, as the shell holds it.</param>
    public static string ToString(PSObject shown)
    {
        ArgumentNullException.ThrowIfNull(shown);
        return SnmpText.Escape(shown.BaseObject.ToString() ?? string.Empty, keepLines: true);
    }

    /// <summary><paramref name="view"/>, with every text property that holds a control character printing it escaped.</summary>
    /// <param name="view">What a cmdlet is about to write.</param>
    internal static PSObject Safe(PSObject view)
    {
        foreach (PSNoteProperty note in view.Properties.Match("*", PSMemberTypes.NoteProperty).OfType<PSNoteProperty>())
            if (Escaped(note.Value) is { } escaped) note.Value = escaped;

        // A record's own properties: an instance member of the same name stands in front of each that needs one. The
        // shell's own object has only notes, and a generic row's columns are notes over its dictionary.
        object read = view.BaseObject;
        if (read is PSCustomObject or IEnumerable) return view;
        foreach (PropertyInfo property in TextOf.GetOrAdd(read.GetType(), static type =>
            [.. type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(property => property.PropertyType == typeof(string) && property.GetIndexParameters().Length == 0)]))
        {
            if (Escaped(property.GetValue(read)) is { } escaped) view.Properties.Add(new PSNoteProperty(property.Name, escaped));
        }

        return view;
    }

    // Escape answers the very string it was given when there is nothing to escape in it.
    private static PSObject? Escaped(object? value)
    {
        if (value is not string text || ReferenceEquals(SnmpText.Escape(text, keepLines: true), text)) return null;
        var shown = new PSObject(text);
        shown.Members.Add(Shown.Copy());
        return shown;
    }
}
