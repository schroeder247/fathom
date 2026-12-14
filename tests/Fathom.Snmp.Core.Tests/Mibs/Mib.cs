// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
namespace Fathom.Core.Tests;

/// <summary>
/// The one line an author writes to get their MIBs typed. Everything under it is generated from the
/// <c>.mib</c> files listed as <c>AdditionalFiles</c> items. No module is named, because a module is where
/// a definition was written down and not part of what the object is: every module compiled fills this one
/// tree, and nothing ever has to name one to reach an object.
/// </summary>
[MibTree]
public static partial class Mib;
