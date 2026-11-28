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
    /// The process's console, when its input is a terminal; <see cref="None"/> when it is a pipe or a file. A
    /// secret is read key by key with <see cref="Console.ReadKey(bool)"/> intercepting each one, which is how .NET
    /// reads without echo — there is no masked <c>ReadLine</c> in the BCL.
    /// </summary>
    public static CliTerminal Console() => System.Console.IsInputRedirected ? None : new(System.Console.ReadLine, ReadHidden);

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
