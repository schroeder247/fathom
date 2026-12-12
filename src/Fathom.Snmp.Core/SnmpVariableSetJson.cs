// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Fathom.Snmp;

namespace Fathom;

public sealed partial class SnmpVariableSet
{
    /// <summary>
    /// <b>The set, saved: its JSON.</b> One entry per variable — the OID, the MIB's name for it (for a reader;
    /// ignored on the way back), the SMI syntax, and the value — so a capture written today is served tomorrow
    /// by an agent the configuration declares (<c>Agents:&lt;name&gt;:Serves</c>), with no code.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The value is what <see cref="SnmpValue.From(object?, SmiType?)"/> reads for its syntax: a number in
    /// invariant digits (a TimeTicks in hundredths), an address or an OID dotted, an OCTET STRING as its text.
    /// Bytes that are not text (a MAC address, an Opaque) are written as <c>Hex</c> instead, so nothing is
    /// guessed on the way back and every syntax comes back as what it was.
    /// </para>
    /// <para>
    /// Hand-rolled only as far as the shape: Net-SNMP has no saved form of an agent's state that a .NET SDK
    /// reads (snmpsim's <c>.snmprec</c> is a third-party format), the EF store keeps samples over time rather
    /// than one instant, and <see cref="SnmpValue.Deconstruct"/> is a column pair, deliberately not a file.
    /// System.Text.Json, source-generated, does the writing.
    /// </para>
    /// <example>
    /// <code language="json">
    /// { "Variables": [ { "Oid": "1.3.6.1.2.1.1.5.0", "Name": "sysName.0", "Type": "OctetString", "Value": "lab-router" } ] }
    /// </code>
    /// </example>
    /// </remarks>
    public string ToJson()
        => JsonSerializer.Serialize(
            new SnmpVariableSetFile([.. Entries.Select(entry => SnmpVariableSetFileEntry.Of(entry.Oid, entry.Name, entry.Value))]),
            SnmpVariableSetJson.Default.SnmpVariableSetFile);

    /// <summary>
    /// The set a file holds, by its extension: a recording in snmpsim's format (<c>.snmprec</c>, what <c>fathom snapshot</c>
    /// and <c>Export-SnmpSnapshot</c> write), or a set saved as JSON (<see cref="ToJson"/>) — what an agent's
    /// <c>Serves</c> and an AgentX subagent's name.
    /// </summary>
    /// <param name="path">The file.</param>
    /// <param name="mib">How its OIDs are named; the standard corpus by default.</param>
    /// <exception cref="FormatException">The file is not the format its extension says, or a value does not read as its syntax.</exception>
    public static SnmpVariableSet Load(string path, SnmpMib? mib = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        return string.Equals(Path.GetExtension(path), ".snmprec", StringComparison.OrdinalIgnoreCase)
            ? SnmpRecording.LoadSnmprec(path, mib)
            : FromJson(File.ReadAllText(path), mib);
    }

    /// <summary>A set saved by <see cref="ToJson"/>, read back.</summary>
    /// <param name="json">The JSON.</param>
    /// <param name="mib">How its OIDs are named; the standard corpus by default.</param>
    /// <param name="target">Whose variables these are, if anyone's.</param>
    /// <exception cref="FormatException">The JSON is not a saved variable set, or an entry's value does not read as its syntax.</exception>
    public static SnmpVariableSet FromJson(string json, SnmpMib? mib = null, SnmpTarget? target = null)
    {
        ArgumentNullException.ThrowIfNull(json);
        SnmpVariableSetFile file;
        try
        {
            file = JsonSerializer.Deserialize(json, SnmpVariableSetJson.Default.SnmpVariableSetFile)
                ?? throw new FormatException("the JSON is null, not a saved variable set");
        }
        catch (JsonException failed)
        {
            throw new FormatException($"not a saved variable set: {failed.Message}", failed);
        }

        return From(file.Variables.Select(entry => entry.ToVarbind()), mib, target);
    }
}

/// <summary>A variable set as a file holds it.</summary>
/// <param name="Variables">Its variables, in OID order.</param>
internal sealed record SnmpVariableSetFile(IReadOnlyList<SnmpVariableSetFileEntry> Variables);

/// <summary>One variable as a file holds it.</summary>
/// <param name="Oid">The OID, dotted.</param>
/// <param name="Name">The MIB's name for it; for a reader, ignored when read back.</param>
/// <param name="Type">The SMI syntax.</param>
/// <param name="Value">The value, as <see cref="SnmpValue.From(object?, SmiType?)"/> reads it for <paramref name="Type"/>.</param>
/// <param name="Hex">The value's bytes, for an OCTET STRING that is not text or an Opaque.</param>
internal sealed record SnmpVariableSetFileEntry(string Oid, string? Name, SmiType Type, string? Value = null, string? Hex = null)
{
    public static SnmpVariableSetFileEntry Of(Oid oid, string? name, SnmpValue value)
    {
        string? text = value.Type switch
        {
            SmiType.Integer => value.AsInt64().ToString(CultureInfo.InvariantCulture),
            SmiType.Counter32 or SmiType.Gauge32 or SmiType.TimeTicks or SmiType.Counter64 => value.AsUInt64().ToString(CultureInfo.InvariantCulture),
            SmiType.OctetString when Text(value.AsBytes()) is { } words => words,
            SmiType.OctetString or SmiType.Opaque => null,
            SmiType.Null or SmiType.NoSuchObject or SmiType.NoSuchInstance or SmiType.EndOfMibView => null,
            _ => value.ToString(),                                                  // an address, an OID: dotted
        };
        string? hex = value.Type is SmiType.OctetString or SmiType.Opaque && text is null ? Convert.ToHexString(value.AsBytes()) : null;
        return new SnmpVariableSetFileEntry(oid.ToString(), name, value.Type, text, hex);
    }

    public Varbind ToVarbind()
    {
        try
        {
            SnmpValue value = Type switch
            {
                SmiType.Null or SmiType.NoSuchObject or SmiType.NoSuchInstance or SmiType.EndOfMibView => SnmpValue.FromParts(Type, 0, null),
                _ when Hex is not null => SnmpValue.From(Convert.FromHexString(Hex), Type),
                _ => SnmpValue.From(Value, Type),
            };
            return new Varbind(Snmp.Oid.Parse(Oid), value);
        }
        catch (Exception failed) when (failed is FormatException or OverflowException or ArgumentException or InvalidCastException)
        {
            throw new FormatException($"'{Oid}': '{Value ?? Hex}' is not a {Type}: {failed.Message}", failed);
        }
    }

    // Text when the bytes are UTF-8 with nothing a terminal would choke on; the hex otherwise.
    private static string? Text(ReadOnlySpan<byte> bytes)
    {
        string text;
        try { text = new System.Text.UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes); }
        catch (ArgumentException) { return null; }
        foreach (char c in text)
            if (char.IsControl(c) && c is not ('\t' or '\n' or '\r')) return null;
        return text;
    }
}

// Read strictly: a Serves file is one an administrator edits, and a key it does not know or repeats is a mistake to
// name, not one to serve -- dropped, a misspelled "Value" served the object empty, and an INTEGER as 0.
[JsonSourceGenerationOptions(WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, UseStringEnumConverter = true,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, AllowDuplicateProperties = false)]
[JsonSerializable(typeof(SnmpVariableSetFile))]
internal sealed partial class SnmpVariableSetJson : JsonSerializerContext
{
}
