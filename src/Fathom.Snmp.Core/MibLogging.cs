// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.Logging;

namespace Fathom;

/// <summary>
/// What importing a MIB has to say for itself. Source-generated, so a disabled level costs a branch — and
/// separated from the polling messages because importing happens once at startup while those happen
/// per sample.
/// </summary>
internal static partial class MibLog
{
    [LoggerMessage(EventId = 2000, Level = LogLevel.Debug, Message = "Imported {ModuleCount} MIB module(s): {NodeCount} object(s) resolved")]
    public static partial void ModulesImported(this ILogger logger, int moduleCount, int nodeCount);

    [LoggerMessage(EventId = 2001, Level = LogLevel.Warning, Message = "MIB object '{Name}' from module {Module} could not be resolved to an OID (unresolved anchor '{Anchor}')")]
    public static partial void DefinitionUnresolved(this ILogger logger, string name, string module, string anchor);

    [LoggerMessage(EventId = 2002, Level = LogLevel.Information, Message = "Loading MIB modules from directory {Directory}")]
    public static partial void DirectoryLoading(this ILogger logger, string directory);

    [LoggerMessage(EventId = 2003, Level = LogLevel.Warning, Message = "MIB module {Module} could not be parsed and was skipped; every other module still resolves")]
    public static partial void ModuleParseFailed(this ILogger logger, string module, Exception exception);

    [LoggerMessage(EventId = 2004, Level = LogLevel.Warning, Message = "MIB file {File} could not be read and was skipped")]
    public static partial void ModuleFileUnreadable(this ILogger logger, string file, Exception exception);
}
