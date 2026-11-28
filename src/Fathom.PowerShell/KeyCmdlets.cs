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
///   <code>ConvertTo-SnmpUsmKey -Passphrase 'a long passphrase' -Auth HmacSha256 -Priv Aes128</code>
/// </example>
[Cmdlet(VerbsData.ConvertTo, "SnmpUsmKey")]
[OutputType(typeof(PSObject))]
public sealed class ConvertToSnmpUsmKeyCommand : PSCmdlet
{
    /// <summary>The authentication passphrase.</summary>
    [Parameter(Mandatory = true, Position = 0, ValueFromPipeline = true, ValueFromPipelineByPropertyName = true)]
    public string Passphrase { get; set; } = string.Empty;

    /// <summary>Which authentication protocol's hash expands it.</summary>
    [Parameter(Position = 1, ValueFromPipelineByPropertyName = true)]
    public AuthProtocol Auth { get; set; } = AuthProtocol.HmacSha256;

    /// <summary>The privacy protocol, when a privacy key is wanted too.</summary>
    [Parameter(ValueFromPipelineByPropertyName = true)]
    public PrivProtocol Priv { get; set; } = PrivProtocol.None;

    /// <summary>The privacy passphrase; the authentication one when unset, as most deployments use one for both.</summary>
    [Parameter(ValueFromPipelineByPropertyName = true)]
    public string? PrivPassphrase { get; set; }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        var key = new PSObject();
        key.Properties.Add(new PSNoteProperty("Auth", Auth));
        key.Properties.Add(new PSNoteProperty("AuthKey", Convert.ToHexString(UsmCrypto.Ku(Auth, Passphrase))));
        if (Priv is not PrivProtocol.None)
        {
            key.Properties.Add(new PSNoteProperty("Priv", Priv));
            // The privacy key expands under the AUTHENTICATION hash (RFC 3414 §2.6): the priv protocol says how
            // long the localized key must be, never how the passphrase is expanded.
            key.Properties.Add(new PSNoteProperty("PrivKey", Convert.ToHexString(UsmCrypto.Ku(Auth, PrivPassphrase ?? Passphrase))));
        }

        key.TypeNames.Insert(0, "Fathom.SnmpUsmKey");
        WriteObject(key);
    }
}
