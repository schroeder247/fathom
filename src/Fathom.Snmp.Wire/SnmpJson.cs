// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Fathom.Snmp;

// The value types as System.Text.Json and TypeDescriptor see them (design review BCL-04). Without these a serializer
// walked the public members: an OID came out as an array of numbers and a value as its type alone, its payload gone,
// and neither could be read back. Each converter writes the canonical text the type already parses.

/// <summary>An <see cref="Oid"/> as JSON: its dotted text (<c>"1.3.6.1.2.1.1.3.0"</c>), also as a property name.</summary>
internal sealed class OidJsonConverter : JsonConverter<Oid>
{
    public override Oid Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        => reader.TokenType is JsonTokenType.String && Oid.TryParse(reader.GetString(), null, out Oid oid)
            ? oid
            : throw new JsonException("an OID is written as dotted text, such as \"1.3.6.1.2.1.1.3.0\"");

    public override void Write(Utf8JsonWriter writer, Oid value, JsonSerializerOptions options) => writer.WriteStringValue(value.ToString());

    public override Oid ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => Oid.Parse(reader.GetString()!);

    public override void WriteAsPropertyName(Utf8JsonWriter writer, Oid value, JsonSerializerOptions options) => writer.WritePropertyName(value.ToString());
}

/// <summary>
/// An <see cref="SnmpValue"/> as JSON: <c>{"type":"Counter32","value":42}</c>. The type is the name the text form of a
/// <see cref="Varbind"/> uses; a number is a JSON number, octets are <c>"0x…"</c> hex, an address and an OID are their
/// text, and NULL and the exception values have no <c>value</c>. What is written is read back as the same value.
/// </summary>
internal sealed class SnmpValueJsonConverter : JsonConverter<SnmpValue>
{
    public override SnmpValue Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType is not JsonTokenType.StartObject) throw Malformed();
        string? type = null, payload = string.Empty;
        while (reader.Read() && reader.TokenType is JsonTokenType.PropertyName)
        {
            bool isType = reader.ValueTextEquals("type"u8), isValue = reader.ValueTextEquals("value"u8);
            reader.Read();
            if (isType) type = reader.GetString();
            else if (isValue)
            {
                payload = reader.TokenType switch
                {
                    JsonTokenType.Number => System.Text.Encoding.UTF8.GetString(reader.ValueSpan),
                    JsonTokenType.String => reader.GetString(),
                    JsonTokenType.Null => string.Empty,
                    _ => throw Malformed(),
                };
            }
            else reader.Skip();
        }

        return type is not null && Varbind.TryDecode(type, payload ?? string.Empty, out SnmpValue value) ? value : throw Malformed();
    }

    public override void Write(Utf8JsonWriter writer, SnmpValue value, JsonSerializerOptions options)
    {
        string text = Varbind.Encode(value);
        int colon = text.IndexOf(':', StringComparison.Ordinal);
        writer.WriteStartObject();
        writer.WriteString("type"u8, text.AsSpan(0, colon));
        if (value.Number is { } number)
        {
            writer.WritePropertyName("value"u8);
            writer.WriteRawValue(number.ToString(CultureInfo.InvariantCulture), skipInputValidation: true);
        }
        else if (colon + 1 < text.Length) writer.WriteString("value"u8, text.AsSpan(colon + 1).Trim());
        writer.WriteEndObject();
    }

    private static JsonException Malformed() => new("an SNMP value is written as {\"type\":\"Counter32\",\"value\":42}: the type as a variable's text names it, and its number, text or 0x octets");
}

/// <summary>An <see cref="Oid"/> from and to its dotted text, for <see cref="TypeDescriptor"/>: configuration binding, designers, and anything else that converts by type.</summary>
internal sealed class OidTypeConverter : TypeConverter
{
    public override bool CanConvertFrom(ITypeDescriptorContext? context, Type sourceType) => sourceType == typeof(string) || base.CanConvertFrom(context, sourceType);

    public override object? ConvertFrom(ITypeDescriptorContext? context, CultureInfo? culture, object value)
        => value is string text ? Oid.Parse(text, culture) : base.ConvertFrom(context, culture, value);

    public override object? ConvertTo(ITypeDescriptorContext? context, CultureInfo? culture, object? value, Type destinationType)
        => destinationType == typeof(string) && value is Oid oid ? oid.ToString() : base.ConvertTo(context, culture, value, destinationType);
}
