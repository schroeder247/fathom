// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
namespace Fathom.Snmp;

/// <summary>The security level a request arrived under (RFC 3411).</summary>
public enum SnmpSecurityLevel
{
    /// <summary>Neither authenticated nor encrypted (v1/v2c community, or a noAuth v3 user).</summary>
    NoAuthNoPriv,
    /// <summary>Authenticated, not encrypted.</summary>
    AuthNoPriv,
    /// <summary>Authenticated and encrypted.</summary>
    AuthPriv,
}
