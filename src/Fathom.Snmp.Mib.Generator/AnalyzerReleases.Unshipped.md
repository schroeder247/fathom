; Unshipped analyzer release
; https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md
; This Source Code Form is subject to the terms of the Mozilla Public
; License, v. 2.0. If a copy of the MPL was not distributed with this
; file, You can obtain one at https://mozilla.org/MPL/2.0/.
; SPDX-FileCopyrightText: 2026 Fathom contributors
; SPDX-License-Identifier: MPL-2.0

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|------
FA2001 | Fathom.Mib | Warning | MibSourceGenerator — a definition of a .mib file was skipped
FA2002 | Fathom.Mib | Error | MibSourceGenerator — a .mib file holds no module the parser could read
