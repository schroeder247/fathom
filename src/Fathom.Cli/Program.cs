// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Cli;

// Ctrl-C ends the read rather than the process: a walk in flight gets to stop cleanly, and the exit code
// still says what happened.
using var stopping = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    stopping.Cancel();
};

return await new CliApp(Console.Out, Console.Error, terminal: CliTerminal.Console()).RunAsync(args, stopping.Token).ConfigureAwait(false);
