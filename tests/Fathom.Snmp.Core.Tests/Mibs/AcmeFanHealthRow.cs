// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
namespace Fathom.Core.Tests;

/// <summary>
/// One row of ACME's fan health, declared here and filled by the build from <c>Mibs/ACME-FAN-MIB.mib</c>: an
/// enumerated INTEGER and a BITS column, the two shapes a module names numbers in.
/// </summary>
[MibTable("acmeFanHealthTable")]
public partial record AcmeFanHealthRow;
