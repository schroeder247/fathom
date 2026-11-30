// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.CommandLine;
using System.CommandLine.Invocation;
using System.Reflection;
using Fathom.Snmp;

namespace Fathom.Cli;

/// <summary>
/// <b>The command line over the Fathom SDK</b>, its commands named for the task and mirroring the PowerShell
/// module: <c>fathom get</c> is <c>Get-SnmpValue</c>, <c>fathom walk</c> is <c>Invoke-SnmpWalk</c>,
/// <c>fathom set</c> is <c>Set-SnmpValue</c>. Every option is a long word that says what it is.
/// </summary>
/// <remarks>
/// <para>
/// Written against <see cref="TextWriter"/>s rather than <see cref="Console"/> so the commands are testable
/// in-process: the surface under test is then the one the binary runs, rather than a parallel implementation
/// a test drives. The terminal and the environment come in the same way, so a test can answer a prompt and
/// supply a passphrase without touching the process's own.
/// </para>
/// <para>
/// The exit codes are the shell's contract: <c>0</c> done, <c>1</c> the device did not answer or refused,
/// <c>2</c> the command was wrong. A script distinguishes "the switch is down" from "I typed it wrong", and
/// collapsing those into one code is what makes CLI error handling guesswork.
/// </para>
/// </remarks>
internal sealed partial class CliApp
{
    private readonly TextWriter _out;
    private readonly TextWriter _error;
    private readonly SnmpMib _mib;
    private readonly CliTerminal _terminal;
    private readonly Func<string, string?> _environment;
    private readonly CliSyntax _syntax;

    /// <summary>Create the application.</summary>
    /// <param name="output">Where results go.</param>
    /// <param name="error">Where diagnostics, questions and the log go.</param>
    /// <param name="mib">How names resolve before <c>--mibs</c> adds to it; the embedded standard set when not given.</param>
    /// <param name="terminal">Who can be asked; nobody when not given, as for a script.</param>
    /// <param name="environment">The environment a passphrase is read from; the process's when not given.</param>
    public CliApp(TextWriter output, TextWriter error, SnmpMib? mib = null, CliTerminal? terminal = null, Func<string, string?>? environment = null)
    {
        _out = output ?? throw new ArgumentNullException(nameof(output));
        _error = error ?? throw new ArgumentNullException(nameof(error));
        _mib = mib ?? SnmpMib.Default;
        _terminal = terminal ?? CliTerminal.None;
        _environment = environment ?? Environment.GetEnvironmentVariable;
        _syntax = new CliSyntax(this);
    }

    /// <summary>Run one command.</summary>
    /// <param name="args">The command and its arguments.</param>
    /// <param name="cancellationToken">Ends the command: a walk in flight stops cleanly, a watch ends.</param>
    /// <returns>The process exit code.</returns>
    public async Task<int> RunAsync(string[] args, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);

        // Nothing at all asks for nothing: what the commands are, where a pipe will not swallow it.
        if (args.Length == 0)
        {
            await _syntax.Root.Parse(["--help"], _syntax.Parser).InvokeAsync(Invocation(_error), cancellationToken).ConfigureAwait(false);
            return 2;
        }

        ParseResult parse = _syntax.Root.Parse(args, _syntax.Parser);
        if (parse.Action is ParseErrorAction) return await ParseErrorsAsync(parse).ConfigureAwait(false);

        try
        {
            return await parse.InvokeAsync(Invocation(_out), cancellationToken).ConfigureAwait(false);
        }
        catch (SnmpUnknownObjectException typo)
        {
            // A name no loaded MIB defines is an SnmpException by type, but the caller's typo by meaning: the
            // code that says "your command was wrong", so a script does not retry what cannot work.
            await _error.WriteLineAsync($"fathom: {typo.Message}").ConfigureAwait(false);
            return 2;
        }
        catch (SnmpException failure)
        {
            // The device's fault, not the caller's: a distinct code so a script can retry rather than
            // conclude it typed the command wrong.
            await _error.WriteLineAsync($"fathom: {failure.Message}").ConfigureAwait(false);
            return 1;
        }
        catch (Exception failure) when (failure is FormatException or ArgumentException or InvalidOperationException or IOException or InvalidDataException or NotSupportedException)
        {
            // A host name that resolves to nothing arrives here as the FormatException SnmpAddress.Resolve
            // throws: the address as written names no device, which is the command's fault.
            await _error.WriteLineAsync($"fathom: {failure.Message}").ConfigureAwait(false);
            return 2;
        }
    }

    /// <summary>The build's informational version (<c>0.1.0-alpha.5+…</c>), what <c>--version</c> prints.</summary>
    internal static string InformationalVersion =>
        typeof(CliApp).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(CliApp).Assembly.GetName().Version?.ToString()
        ?? "unknown";

    // The framework's exception handler would print a stack and exit 1 -- the device's code -- for what is often the
    // command's fault, and its Ctrl-C handling would race Program's; fathom maps both itself.
    private static InvocationConfiguration Invocation(TextWriter output) => new()
    {
        Output = output,
        Error = output,
        EnableDefaultExceptionHandler = false,
        ProcessTerminationTimeout = null,
    };

    /// <summary>
    /// Every parse error, one line each, then where the usage is: the command's fault, so 2. A dash word the
    /// parser could not place is an option nobody has, and says so -- the old spelling's replacement where it
    /// has one -- in place of the parser's "Unrecognized command or argument".
    /// </summary>
    private async Task<int> ParseErrorsAsync(ParseResult parse)
    {
        string[] unplaced = [.. parse.UnmatchedTokens.Where(token => token.Length > 1 && token[0] == '-')];
        IEnumerable<string> messages = unplaced.Select(CliSyntax.NotAnOption)
            .Concat(parse.Errors.Select(error => error.Message).Where(message => !unplaced.Any(token => message.Contains($"'{token}'", StringComparison.Ordinal))));
        foreach (string message in messages.Distinct(StringComparer.Ordinal))
            await _error.WriteLineAsync($"fathom: {message}").ConfigureAwait(false);
        await _error.WriteLineAsync($"see: {_syntax.Usage(parse.CommandResult.Command)} --help").ConfigureAwait(false);
        return 2;
    }
}
