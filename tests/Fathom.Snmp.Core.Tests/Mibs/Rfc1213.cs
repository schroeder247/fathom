// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
namespace Fathom.Core.Tests;

/// <summary>
/// The same objects again, taken one module at a time and named after it — so the root of the path IS the
/// module. Declaring several of these is how you keep each file's view separate; declaring one with no
/// module named (see <see cref="Mib"/>) is how you get them merged into the single tree they really form.
/// </summary>
[MibTree("RFC1213-MIB")]
public static partial class Rfc1213;
