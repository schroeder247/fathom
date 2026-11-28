// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Xunit;

namespace Fathom.Cli.Tests;

/// <summary>
/// Runs <c>fathom</c> in-process, so the surface under test is the one the binary runs. The environment is an
/// empty map unless a test gives one, so a passphrase variable set on the machine running the suite never
/// reaches a test; the terminal is none (a pipe, a script) unless a test scripts one.
/// </summary>
internal static class Cli
{
    public static Task<(int Code, string Out, string Error)> RunAsync(params string[] args)
        => RunAsync(CliTerminal.None, new Dictionary<string, string>(), args);

    public static async Task<(int Code, string Out, string Error)> RunAsync(
        CliTerminal terminal, IReadOnlyDictionary<string, string> environment, params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        int code = await new CliApp(output, error, terminal: terminal, environment: name => environment.GetValueOrDefault(name))
            .RunAsync(args, TestContext.Current.CancellationToken);
        return (code, output.ToString(), error.ToString());
    }

    /// <summary>A terminal that answers every question with the next of <paramref name="answers"/>, and records what it was asked.</summary>
    public static CliTerminal Answering(params string[] answers)
    {
        var queue = new Queue<string>(answers);
        return new CliTerminal(() => queue.Count > 0 ? queue.Dequeue() : null, () => queue.Count > 0 ? queue.Dequeue() : null);
    }

    /// <summary>The lines of <paramref name="text"/>, trimmed, without the empty ones.</summary>
    public static string[] Lines(string text) => text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
