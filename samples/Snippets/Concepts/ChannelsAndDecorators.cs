// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom;
using Fathom.Snmp;
using Microsoft.Extensions.Logging;

namespace Snippets.Concepts;

// docfx/articles/concepts/channels-and-decorators.md: the decorator shape.
internal static partial class ChannelsAndDecorators
{
    #region channels-and-decorators-audited
    sealed partial class Audited(ISnmpChannel inner, ILogger logger) : SnmpChannelDecorator(inner)
    {
        public override IAsyncEnumerable<SnmpVariableSample> SetAsync(IReadOnlyList<Varbind> values, CancellationToken cancellationToken = default)
        {
            LogSet(values.Count, Target.Name);
            return base.SetAsync(values, cancellationToken);
        }

        [LoggerMessage(Level = LogLevel.Information, Message = "SET {Count} on {Target}")]
        private partial void LogSet(int count, string target);
    }
    #endregion
}
