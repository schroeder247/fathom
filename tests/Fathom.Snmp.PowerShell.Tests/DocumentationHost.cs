// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using System.Management.Automation;
using System.Management.Automation.Host;
using System.Security;
using System.Text;

namespace Fathom.PowerShell.Tests;

/// <summary>
/// <b>What a console would have shown that never reaches a pipeline.</b> <c>-WhatIf</c> says what a write would
/// do by writing a line to the host, not to any stream, so a runspace without a host loses it. This host keeps
/// what is written to it, so a page's <c>-WhatIf</c> example shows the line a reader sees. It cannot prompt:
/// an example that asks is an example that would hang, and fails instead.
/// </summary>
internal sealed class DocumentationHost : PSHost
{
    private readonly Ui _ui = new();

    /// <summary>What was written to the host since the last <see cref="Take"/>.</summary>
    public string Take()
    {
        string text = _ui.Text.ToString();
        _ui.Text.Clear();
        return text;
    }

    public override string Name => "DocumentationHost";

    public override Version Version { get; } = new(1, 0);

    public override Guid InstanceId { get; } = Guid.NewGuid();

    public override PSHostUserInterface UI => _ui;

    public override CultureInfo CurrentCulture => CultureInfo.CurrentCulture;

    public override CultureInfo CurrentUICulture => CultureInfo.CurrentUICulture;

    public override void SetShouldExit(int exitCode) { }

    public override void EnterNestedPrompt() => throw new NotSupportedException("an example cannot enter a nested prompt");

    public override void ExitNestedPrompt() => throw new NotSupportedException("an example cannot leave a nested prompt");

    public override void NotifyBeginApplication() { }

    public override void NotifyEndApplication() { }

    private sealed class Ui : PSHostUserInterface
    {
        public StringBuilder Text { get; } = new();

        public override PSHostRawUserInterface RawUI { get; } = new Raw();

        public override void Write(string value) => Text.Append(value);

        public override void Write(ConsoleColor foregroundColor, ConsoleColor backgroundColor, string value) => Text.Append(value);

        public override void WriteLine(string value) => Text.Append(value).Append('\n');

        // The streams these mirror are read from the pipeline itself; written here too they would print twice.
        public override void WriteErrorLine(string value) { }

        public override void WriteDebugLine(string message) { }

        public override void WriteVerboseLine(string message) { }

        public override void WriteWarningLine(string message) { }

        public override void WriteProgress(long sourceId, ProgressRecord record) { }

        public override string ReadLine() => throw Asks();

        public override SecureString ReadLineAsSecureString() => throw Asks();

        public override Dictionary<string, PSObject> Prompt(string caption, string message, System.Collections.ObjectModel.Collection<FieldDescription> descriptions) => throw Asks();

        public override PSCredential PromptForCredential(string caption, string message, string userName, string targetName) => throw Asks();

        public override PSCredential PromptForCredential(string caption, string message, string userName, string targetName, PSCredentialTypes allowedCredentialTypes, PSCredentialUIOptions options) => throw Asks();

        public override int PromptForChoice(string caption, string message, System.Collections.ObjectModel.Collection<ChoiceDescription> choices, int defaultChoice) => throw Asks();

        private static NotSupportedException Asks() => new("an example asked for input; a page's example must not prompt (use -Confirm:$false or -WhatIf)");
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1814:Prefer jagged arrays over multidimensional", Justification = "The buffer methods override PSHostRawUserInterface, whose signatures are the host API's.")]
    private sealed class Raw : PSHostRawUserInterface
    {
        public override ConsoleColor ForegroundColor { get; set; } = ConsoleColor.Gray;

        public override ConsoleColor BackgroundColor { get; set; } = ConsoleColor.Black;

        public override Coordinates CursorPosition { get; set; }

        public override Coordinates WindowPosition { get; set; }

        public override int CursorSize { get; set; }

        public override Size BufferSize { get; set; } = new(110, 9999);

        public override Size WindowSize { get; set; } = new(110, 50);

        public override Size MaxWindowSize => new(110, 50);

        public override Size MaxPhysicalWindowSize => new(110, 50);

        public override bool KeyAvailable => false;

        public override string WindowTitle { get; set; } = "Fathom";

        public override KeyInfo ReadKey(ReadKeyOptions options) => throw new NotSupportedException("an example cannot read a key");

        public override void FlushInputBuffer() { }

        public override void SetBufferContents(Coordinates origin, BufferCell[,] contents) { }

        public override void SetBufferContents(Rectangle rectangle, BufferCell fill) { }

        public override BufferCell[,] GetBufferContents(Rectangle rectangle) => new BufferCell[0, 0];

        public override void ScrollBufferContents(Rectangle source, Coordinates destination, Rectangle clip, BufferCell fill) { }
    }
}
