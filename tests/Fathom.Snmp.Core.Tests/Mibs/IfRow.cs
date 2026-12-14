// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
namespace Fathom.Core.Tests;

/// <summary>
/// One row of the interfaces table, declared here and filled by the build from
/// <c>Mibs/RFC1213-MIB.mib</c>. The name, the namespace and the accessibility are the author's; only the
/// columns are derived.
/// </summary>
[MibTable("ifTable")]
public partial record IfRow;
