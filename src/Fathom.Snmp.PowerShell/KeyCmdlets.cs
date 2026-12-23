// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Management.Automation;
using Fathom.Snmp;

namespace Fathom.PowerShell;

/// <summary>
/// <b>The key a passphrase means.</b> RFC 3414 §2.6 expands a passphrase to a key before any engine is
/// involved, and that key is what a secret store should hold: it authenticates as the user against every
/// engine, and it is not the words somebody typed and may have typed elsewhere too. Put the hex in the
/// directory's <c>fathomAuthKey</c>, or the configuration's <c>AuthKey</c>, and no passphrase is written anywhere.
/// </summary>
/// <example>
///   <code>ConvertTo-SnmpUsmKey -Passphrase (Read-Host -Prompt 'passphrase' -AsSecureString) -Auth HmacSha256 -Priv Aes128</code>
/// </example>
[Cmdlet(VerbsData.ConvertTo, "SnmpUsmKey")]
[OutputType(typeof(PSObject))]
public sealed class ConvertToSnmpUsmKeyCommand : PSCmdlet
{
    /// <summary>
    /// The authentication passphrase, as the shell keeps a secret: what <c>Read-Host -AsSecureString</c> or a vault
    /// hands over. Never text on the command line, where history and transcripts keep it.
    /// </summary>
    [Parameter(Mandatory = true, Position = 0, ValueFromPipeline = true, ValueFromPipelineByPropertyName = true)]
    public System.Security.SecureString Passphrase { get; set; } = null!;

    /// <summary>Which authentication protocol's hash expands it.</summary>
    [Parameter(Position = 1, ValueFromPipelineByPropertyName = true)]
    [AuthProtocolTransformation]
    public AuthProtocol Auth { get; set; } = AuthProtocol.HmacSha256;

    /// <summary>The privacy protocol, when a privacy key is wanted too.</summary>
    [Parameter(ValueFromPipelineByPropertyName = true)]
    [PrivProtocolTransformation]
    public PrivProtocol Priv { get; set; } = PrivProtocol.None;

    /// <summary>The privacy passphrase; the authentication one when unset, as most deployments use one for both.</summary>
    [Parameter(ValueFromPipelineByPropertyName = true)]
    public System.Security.SecureString? PrivPassphrase { get; set; }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        var key = new PSObject();
        key.Properties.Add(new PSNoteProperty("Auth", Auth));
        string passphrase = Checked(SecretTextTransformationAttribute.Reveal(Passphrase)!, nameof(Passphrase));
        key.Properties.Add(new PSNoteProperty("AuthKey", Convert.ToHexString(UsmCrypto.Ku(Auth, passphrase))));
        if (Priv is not PrivProtocol.None)
        {
            key.Properties.Add(new PSNoteProperty("Priv", Priv));
            // The privacy key expands under the AUTHENTICATION hash (RFC 3414 §2.6): the priv protocol says how
            // long the localized key must be, never how the passphrase is expanded.
            key.Properties.Add(new PSNoteProperty("PrivKey", Convert.ToHexString(UsmCrypto.Ku(Auth, PrivPassphrase is { } priv ? Checked(SecretTextTransformationAttribute.Reveal(priv)!, nameof(PrivPassphrase)) : passphrase))));
        }

        key.TypeNames.Insert(0, "Fathom.SnmpUsmKey");
        WriteObject(key);
    }

    // The rule Add-SnmpUser holds a passphrase to, held before it is a key: the hex of a short one looks like any other,
    // and is a key no agent has, since every agent refuses the passphrase (beta PSB-012). The length, never the text.
    private static string Checked(string passphrase, string parameter)
        => System.Text.Encoding.UTF8.GetByteCount(passphrase) is < UsmUser.MinimumPassphraseLength and int octets
            ? throw FathomRefusals.Refused(
                $"-{parameter} is {octets} octet(s); RFC 3414 §11.2 requires at least {UsmUser.MinimumPassphraseLength}", "PassphraseTooShort", ErrorCategory.InvalidArgument, null)
            : passphrase;
}
