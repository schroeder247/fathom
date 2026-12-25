// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Text;

namespace Fathom.Cli;

/// <summary>
/// <b>Someone to ask.</b> A terminal reads an answer (<c>set</c>'s <c>[y/N]</c>) and a secret (a v3 passphrase,
/// never echoed); a pipe or a script has neither, which is <see cref="None"/>. The questions themselves are
/// written to stderr by the caller, so stdout stays the command's output.
/// </summary>
/// <param name="ReadLine">Reads one answer; <see langword="null"/> at the end of input. <see langword="null"/> when there is no one to ask.</param>
/// <param name="ReadSecret">Reads one secret without echoing it; <see langword="null"/> at the end of input.</param>
internal sealed record CliTerminal(Func<string?>? ReadLine, Func<string?>? ReadSecret)
{
    /// <summary>No terminal: input is redirected, so nothing can be asked.</summary>
    public static CliTerminal None { get; } = new(null, null);

    /// <summary>Whether there is someone to ask.</summary>
    public bool IsInteractive => ReadLine is not null;

    /// <summary>
    /// Whether stderr is a terminal: what decides if the log written there is coloured. The log's own provider would
    /// decide by stdout, and so colour a file (<c>2&gt; log</c>) and leave a terminal plain (<c>| jq</c>).
    /// </summary>
    public bool ErrorIsTerminal { get; init; }

    /// <summary>How many characters a line of the screen holds; <see langword="null"/> when stdout is a file or a pipe.</summary>
    public int? Width { get; init; }

    /// <summary>
    /// The process's console, when its input is a terminal; <see cref="None"/> when it is a pipe or a file. A
    /// secret is read key by key with <see cref="Console.ReadKey(bool)"/> intercepting each one, which is how .NET
    /// reads without echo — there is no masked <c>ReadLine</c> in the BCL.
    /// </summary>
    public static CliTerminal Console()
        => (System.Console.IsInputRedirected ? None : new(System.Console.ReadLine, ReadHidden)) with
        {
            ErrorIsTerminal = !System.Console.IsErrorRedirected,
            Width = System.Console.IsOutputRedirected || System.Console.WindowWidth is not (> 0 and var width) ? null : width,
        };

    /// <summary>One answer, or the command's end, whichever comes first.</summary>
    /// <param name="cancellationToken">Ends the wait: Ctrl-C at a question is not answered with Enter.</param>
    public Task<string?> AnswerAsync(CancellationToken cancellationToken) => ReadAsync(ReadLine, cancellationToken);

    /// <summary>One secret, unechoed, or the command's end, whichever comes first.</summary>
    /// <param name="cancellationToken">Ends the wait.</param>
    public Task<string?> SecretAsync(CancellationToken cancellationToken) => ReadAsync(ReadSecret, cancellationToken);

    // The console has no read a token ends: Console.In.ReadLineAsync(token) looks at the token and then blocks in
    // the same read, and ReadKey takes none. So the read blocks a pool thread of its own and it is the wait a token
    // ends; the read is left behind, and goes with the process.
    private static Task<string?> ReadAsync(Func<string?>? read, CancellationToken cancellationToken)
        => read is null ? Task.FromResult<string?>(null) : Task.Run(read, cancellationToken).WaitAsync(cancellationToken);

    private static string? ReadHidden()
    {
        var secret = new StringBuilder();
        while (true)
        {
            ConsoleKeyInfo key = System.Console.ReadKey(intercept: true);
            switch (key.Key)
            {
                case ConsoleKey.Enter:
                    System.Console.Error.WriteLine();
                    return secret.ToString();
                case ConsoleKey.Backspace when secret.Length > 0:
                    secret.Length--;
                    break;
                case ConsoleKey.Backspace:
                    break;
                default:
                    if (!char.IsControl(key.KeyChar)) secret.Append(key.KeyChar);
                    break;
            }
        }
    }
}
