// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections;
using System.Globalization;
using System.Management.Automation;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;

namespace Fathom.PowerShell;

/// <summary>
/// <b>An authentication protocol by the name an administrator gives it</b>: <c>-Auth SHA</c>, <c>-Auth SHA-256</c>, as
/// snmpd.conf and the command line say them, beside the enumeration's own (<c>HmacSha256</c>) that PowerShell binds alone
/// (<see cref="Fathom.Snmp.SnmpAuthProtocolNames"/>).
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
public sealed class AuthProtocolTransformationAttribute : ArgumentTransformationAttribute
{
    /// <inheritdoc/>
    public override object Transform(EngineIntrinsics engineIntrinsics, object inputData)
        => (inputData is PSObject wrapped ? wrapped.BaseObject : inputData) switch
        {
            string name => AuthProtocol.TryParseName(name, out AuthProtocol protocol)
                ? protocol
                : throw new ArgumentTransformationMetadataException(AuthProtocol.ParseNameMessage(name)),
            object other => other,
        };
}

/// <summary>A privacy protocol by the name an administrator gives it: <c>-Priv AES</c>, <c>-Priv AES-256C</c> (<see cref="Fathom.Snmp.SnmpPrivProtocolNames"/>).</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
public sealed class PrivProtocolTransformationAttribute : ArgumentTransformationAttribute
{
    /// <inheritdoc/>
    public override object Transform(EngineIntrinsics engineIntrinsics, object inputData)
        => (inputData is PSObject wrapped ? wrapped.BaseObject : inputData) switch
        {
            string name => PrivProtocol.TryParseName(name, out PrivProtocol protocol)
                ? protocol
                : throw new ArgumentTransformationMetadataException(PrivProtocol.ParseNameMessage(name)),
            object other => other,
        };
}

/// <summary>A protocol version as snmpget's <c>-v</c> takes one: <c>-Version 1</c>, <c>2c</c>, <c>3</c>. PowerShell alone reads <c>1</c> as the enumeration's number, which is v2c.</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
public sealed class SnmpVersionTransformationAttribute : ArgumentTransformationAttribute
{
    /// <inheritdoc/>
    public override object? Transform(EngineIntrinsics engineIntrinsics, object inputData)
    {
        object? value = inputData is PSObject wrapped ? wrapped.BaseObject : inputData;
        if (value is null or SnmpVersion) return value;
        string? name = Convert.ToString(value, CultureInfo.InvariantCulture);
        if (string.IsNullOrWhiteSpace(name)) return null;                                // a CSV cell left empty
        return SnmpVersion.TryParseName(name, out SnmpVersion version)
            ? version
            : throw new ArgumentTransformationMetadataException(SnmpVersion.ParseNameMessage(name));
    }
}

/// <summary>
/// Bind an interval the way an operator writes one. PowerShell converts a bare number to a
/// <see cref="TimeSpan"/> of <em>ticks</em> (<c>[timespan]30</c> is 3 microseconds) and a bare string to
/// <em>days</em> (<c>[timespan]'30'</c> is 30 days), so <c>-Interval 30</c> without a transform means
/// something no one intends. This makes the unqualified number <b>seconds</b> and accepts the suffixed forms
/// — <c>500ms</c>, <c>30s</c>, <c>5m</c>, <c>1h</c> — as well as a literal <c>00:00:30</c> and a real <see cref="TimeSpan"/>.
/// A conversion the shell gets wrong by default is fixed at binding, not in a doc note (PHILOSOPHY-APPLIED §4).
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
public sealed class IntervalTransformationAttribute : ArgumentTransformationAttribute
{
    /// <summary>
    /// What a blank value means -- a CSV cell left empty, bound by property name -- written as an interval is
    /// (<c>5s</c>); a blank is refused when this is not set.
    /// </summary>
    public string? Blank { get; set; }

    /// <inheritdoc/>
    public override object? Transform(EngineIntrinsics engineIntrinsics, object inputData)
    {
        object value = inputData is PSObject wrapped ? wrapped.BaseObject : inputData;
        // Null is blank too: a row piped by property name with the word unset (Get-SnmpTarget's Timeout) says nothing (beta DOCS-001).
        if ((value is null || value is string blank && string.IsNullOrWhiteSpace(blank)) && Blank is { } unset) return Parse(unset);
        return value switch
        {
            TimeSpan span => Ahead(span, inputData),
            string text => Parse(text),
            // Every numeric type at once (int, long, double, decimal…) — a count of seconds, which is how a
            // poll interval is spoken. Ordered after string, which is itself IConvertible.
            IConvertible number and not bool => Literal(inputData) is { } written
                ? Parse(written)
                : Ahead(TimeSpan.FromSeconds(Convert.ToDouble(number, CultureInfo.InvariantCulture)), inputData),
            _ => value,                                       // let the binder reject anything else against TimeSpan
        };
    }

    // No interval runs backwards. As text a -1 was refused; as a number or a [timespan] it went through to the timer it
    // set, which refused it in its own words, or into the configuration (beta PSB-010).
    private static TimeSpan Ahead(TimeSpan span, object given) => span >= TimeSpan.Zero ? span : throw NotAnInterval(given);

    private static ArgumentTransformationMetadataException NotAnInterval(object given)
        => new($"'{given}' is not an interval: expected 30, 500ms, 30s, 5m, 1h or 00:00:30");

    // In argument mode the shell reads an unquoted `1d` as the decimal literal 1 before any cmdlet sees it
    // (about_Numeric_Literals: `d` is decimal, `s` short, `l` long, `y` sbyte...), so "a number is seconds" turned
    // `-Every 1d` into one second. The engine keeps what was typed on the object it wraps the number in, and that
    // is what the object answers to ToString(): where it carries a suffix, the operator wrote a unit (or a literal
    // that is not a duration, refused as one), and the text is read rather than the number.
    private static string? Literal(object inputData)
        => inputData is PSObject wrapped && wrapped.ToString() is { Length: > 0 } written && char.IsAsciiLetter(written[^1]) ? written : null;

    /// <summary>
    /// A duration an operator wrote with its unit — <c>30s</c>, <c>5m</c>, <c>1h</c>, <c>1d</c> — as the text the
    /// binder reads, or <see langword="null"/> for anything else. Only the suffixed forms: a bare number under
    /// a nested key could be a count as easily as a duration, and the binder's own <c>00:00:30</c> is already right.
    /// </summary>
    /// <param name="text">The value as written.</param>
    internal static string? Suffixed(string text)
        => text.Length >= 2 && char.IsDigit(text[0]) && text[^1] is 's' or 'm' or 'h' or 'd' ? FathomDuration.Normalized(text) : null;   // `500ms` ends in `s` too

    // A bare number is seconds -- the one form a configuration does not take, because there a number is as likely a
    // count -- and every written unit is the SDK's own rule (FathomDuration), so the shell and a configuration agree
    // on what `500ms` and `5m` mean.
    internal static TimeSpan Parse(string text)
    {
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds) && seconds > 0)
            return TimeSpan.FromSeconds(seconds);
        return FathomDuration.TryParse(text)
            ?? throw NotAnInterval(text);
    }
}

/// <summary>
/// <b>A <see cref="FathomConfiguration"/> parameter takes any configuration the shell holds</b> — the object itself, as
/// it is (so a verb that writes on it writes on the caller's), or a hashtable, a context, a section, each through the
/// one <see cref="IConfiguration"/> they all become and the binder and validator a file goes through.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
public sealed class FathomConfigurationTransformationAttribute : ArgumentTransformationAttribute
{
    private static readonly ConfigurationTransformationAttribute Read = new();

    /// <inheritdoc/>
    public override object Transform(EngineIntrinsics engineIntrinsics, object inputData)
        => ConfigurationTransformationAttribute.Plain(inputData) is FathomConfiguration configuration
            ? configuration
            : Read.Transform(engineIntrinsics, inputData) is IConfiguration given ? FathomConfiguration.Bind(given) : inputData;
}

/// <summary>
/// Bind a configuration in whatever form the shell holds it. A hashtable — the form PowerShell writes — becomes
/// the framework's own configuration through the one flattening every form goes through
/// (<see cref="FathomConfiguration.ToConfiguration"/>); a <see cref="FathomContext"/> already <i>is</i> one, so
/// <c>Get-FathomContext | Export-FathomConfiguration</c> writes the current configuration. Values the shell
/// wrapped in <see cref="PSObject"/> are unwrapped on the way, so the SDK only ever sees plain values.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
public sealed class ConfigurationTransformationAttribute : ArgumentTransformationAttribute
{
    /// <inheritdoc/>
    public override object Transform(EngineIntrinsics engineIntrinsics, object inputData) => Plain(inputData) switch
    {
        IConfiguration configuration => configuration,
        FathomConfiguration built => FathomConfiguration.ToConfiguration((IDictionary)FathomConfiguration.ToDictionary(built)),   // the builder's own object
        IDictionary hashtable => FathomConfiguration.ToConfiguration(hashtable),
        _ => inputData,                                        // let the binder reject it against IConfiguration
    };

    /// <summary>The value with every <see cref="PSObject"/> wrapper removed, at every depth.</summary>
    internal static object? Plain(object? value) => value switch
    {
        PSObject wrapped => Plain(wrapped.BaseObject),
        // A secret the shell holds securely is the secret it holds: flattened as any other object it became the
        // text "System.Security.SecureString", and a user declared the careful way could never authenticate.
        System.Security.SecureString or PSCredential => SecretTextTransformationAttribute.Reveal(value),
        // A duration written with its unit, wherever in the configuration it sits: `Interval = '30s'` under an
        // environment binds as thirty seconds, not as the thirty days the binder would read a bare "30" as.
        string text => IntervalTransformationAttribute.Suffixed(text) ?? text,
        IDictionary dictionary => Copy(dictionary),
        IEnumerable items => items.Cast<object?>().Select(Plain).ToList(),
        _ => value,
    };

    private static Dictionary<string, object?> Copy(IDictionary dictionary)
    {
        var plain = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry entry in dictionary)
            plain[Convert.ToString(entry.Key, CultureInfo.InvariantCulture) ?? string.Empty] = Plain(entry.Value);
        return plain;
    }
}

/// <summary>
/// <b>A secret parameter takes what the shell keeps secrets in.</b> A <see cref="System.Security.SecureString"/>
/// (<c>Read-Host -AsSecureString</c>, a vault's answer) or a <see cref="PSCredential"/> binds to a parameter that
/// reads text -- a community, which an operator may equally type as <c>public</c> -- as the text it holds.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
public sealed class SecretTextTransformationAttribute : ArgumentTransformationAttribute
{
    /// <summary>What a blank value means -- a CSV cell left empty, bound by property name; it stays blank when this is not set.</summary>
    public string? Blank { get; set; }

    /// <inheritdoc/>
    public override object Transform(EngineIntrinsics engineIntrinsics, object inputData)
    {
        object value = inputData is PSObject wrapped ? wrapped.BaseObject : inputData;
        if ((value is null || value is string blank && string.IsNullOrWhiteSpace(blank)) && Blank is { } unset) return unset;
        return Reveal(value) ?? inputData;
    }

    /// <summary>The text a secure value holds; <see langword="null"/> for anything that is not one.</summary>
    /// <param name="value">The value as the shell holds it.</param>
    internal static string? Reveal(object? value) => value switch
    {
        System.Security.SecureString secure => new System.Net.NetworkCredential(string.Empty, secure).Password,
        PSCredential credential => credential.GetNetworkCredential().Password,
        _ => null,
    };
}

/// <summary>
/// <b>A blank cell is a value not given.</b> A row from <c>Import-Csv</c> binds its columns by name, and a cell left
/// empty arrives as the empty string: for a count the shell turns that into <c>0</c> (<c>-Retries 0</c>, asked once,
/// without a word), and for a version or a user into a value that names nothing. This reads a blank as the
/// parameter's own default.
/// </summary>
/// <param name="unset">What the parameter is when not given.</param>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
public sealed class BlankIsUnsetAttribute(object? unset) : ArgumentTransformationAttribute
{
    /// <summary>What the parameter is when not given.</summary>
    public object? Unset { get; } = unset;

    /// <inheritdoc/>
    public override object? Transform(EngineIntrinsics engineIntrinsics, object inputData)
        => (inputData is PSObject wrapped ? wrapped.BaseObject : inputData) switch
        {
            null => Unset,                                                                     // a row's unset word (beta DOCS-001)
            string text when string.IsNullOrWhiteSpace(text) => Unset,
            _ => inputData,
        };
}

/// <summary>
/// <b>An object's name parameter takes the thing that has one.</b> What a read answers (<c>Get-SnmpValue core-1 sysName</c>),
/// a node of the MIB or a varbind names its object by its OID, so piped to <c>Get-SnmpMibNode</c> or <c>Resolve-SnmpName</c> it
/// is that OID. As text it is <c>sysName.0 = core-1</c>, which no MIB defines (beta PSB-008).
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
public sealed class ObjectNameTransformationAttribute : ArgumentTransformationAttribute
{
    /// <inheritdoc/>
    public override object Transform(EngineIntrinsics engineIntrinsics, object inputData) => Plain(inputData) switch
    {
        SnmpVariableSample sample => sample.Object.Oid.ToString(),
        SnmpObjectReference reference => reference.Oid.ToString(),
        Oid oid => oid.ToString(),
        string or null => inputData,
        // A row of the shell's own (Select-Object Oid, Import-Csv), or any other object that says its OID.
        _ => Plain(PSObject.AsPSObject(inputData).Properties["Oid"]?.Value) switch
        {
            Oid oid => oid.ToString(),
            string text => text,
            _ => inputData,
        },
    };

    private static object? Plain(object? value) => value is PSObject wrapped ? wrapped.BaseObject : value;
}
