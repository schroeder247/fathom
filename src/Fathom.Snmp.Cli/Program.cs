// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Runtime.InteropServices;
using Fathom.Cli;

// The process owns its signals. The first Ctrl-C or SIGTERM cancels the command's token and keeps the process
// alive, so a walk in flight stops where it is and the command exits with the shell's 128 + signal; a second one is
// left to the runtime's default, which ends the process at once for whoever pressed twice. Which signal came is
// kept, because the exit code says it.
using var stopping = new CancellationTokenSource();
PosixSignal? raised = null;
void Stop(PosixSignalContext signal)
{
    if (raised is not null) return;                                        // the second: the runtime's default ends it
    raised = signal.Signal;
    signal.Cancel = true;
    // Cancelled asynchronously: the handler returns at once, so no callback the command registered runs on the
    // runtime's signal thread, and none of them can hold it while the next signal waits.
    _ = stopping.CancelAsync();
}

using PosixSignalRegistration interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, Stop);
using PosixSignalRegistration terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Stop);

using CliConsole console = CliConsole.Open();
return await new CliApp(console.Out, console.Error, terminal: CliTerminal.Console(), signal: () => raised, input: Console.In)
    .RunAsync(args, stopping.Token).ConfigureAwait(false);
