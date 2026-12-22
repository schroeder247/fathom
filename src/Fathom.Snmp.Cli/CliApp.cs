// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.CommandLine;
using System.CommandLine.Invocation;
using System.Reflection;
using System.Runtime.InteropServices;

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
/// The exit codes are the shell's contract, and <see cref="CliExit"/> is where they are: a script tells "the switch
/// is down" from "the passphrase is wrong" from "I typed it wrong" by the code alone. A failure is one
/// <c>fathom: …</c> line on stderr saying what to try; a command that is interrupted says nothing more.
/// </para>
/// </remarks>
internal sealed partial class CliApp
{
    private readonly TextWriter _out;
    private readonly TextWriter _error;
    private readonly TextReader _input;
    private readonly CliTerminal _terminal;
    private readonly Func<string, string?> _environment;
    private readonly Func<PosixSignal?> _signal;
    private readonly string _userConfiguration;
    private readonly CliSyntax _syntax;
    private CliTelemetry? _telemetry;

    /// <summary>Create the application.</summary>
    /// <param name="output">Where results go.</param>
    /// <param name="error">Where diagnostics, questions and the log go.</param>
    /// <param name="terminal">Who can be asked; nobody when not given, as for a script.</param>
    /// <param name="environment">The environment a passphrase, a community and the default configuration are read from; the process's when not given.</param>
    /// <param name="signal">The signal that has been raised at the process, when one has: what an interrupted command's exit code says.</param>
    /// <param name="userConfiguration">The folder the per-user configuration is looked for in; the platform's when not given.</param>
    /// <param name="input">Where a list of targets is read from when a command's target is <c>-</c>; nothing when not given.</param>
    public CliApp(
        TextWriter output, TextWriter error, CliTerminal? terminal = null, Func<string, string?>? environment = null,
        Func<PosixSignal?>? signal = null, string? userConfiguration = null, TextReader? input = null)
    {
        _out = output ?? throw new ArgumentNullException(nameof(output));
        _error = error ?? throw new ArgumentNullException(nameof(error));
        _input = input ?? TextReader.Null;
        _terminal = terminal ?? CliTerminal.None;
        _environment = environment ?? Environment.GetEnvironmentVariable;
        _signal = signal ?? (static () => null);
        _userConfiguration = userConfiguration ?? CliReach.UserConfigurationFolder;
        _syntax = new CliSyntax(this);
    }

    /// <summary>Run one command.</summary>
    /// <param name="args">The command and its arguments.</param>
    /// <param name="cancellationToken">Ends the command, as a signal does: a walk in flight stops cleanly, a watch ends.</param>
    /// <returns>The process exit code, one of <see cref="CliExit"/>'s.</returns>
    public async Task<int> RunAsync(string[] args, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);

        // Nothing at all asks for nothing: what the commands are, where a pipe will not swallow it.
        if (args.Length == 0)
        {
            await _syntax.Root.Parse(["--help"], _syntax.Parser).InvokeAsync(Invocation(_error), cancellationToken).ConfigureAwait(false);
            return CliExit.Usage;
        }

        ParseResult parse = _syntax.Root.Parse(args, _syntax.Parser);
        if (parse.Action is ParseErrorAction) return await ParseErrorsAsync(parse).ConfigureAwait(false);

        using CliTelemetry? telemetry = _telemetry = CliTelemetry.Open(_environment, InformationalVersion);
        try
        {
            return await parse.InvokeAsync(Invocation(_out), cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || _signal() is not null)
        {
            // Interrupted: the command stopped where it was, and the code is the shell's for the signal. Nothing is
            // said -- whoever pressed Ctrl-C knows.
            return CliExit.Of(_signal());
        }
        catch (IOException closed) when (CliConsole.IsClosedPipe(closed))
        {
            // The reader of standard output has what it wanted and closed the pipe (a head -1 after a walk): the
            // command ends there, asking the target nothing more, and that is success -- with nothing said, as head expects.
            return CliExit.Done;
        }
#pragma warning disable CA1031 // the boundary: every failure leaves as one line and a code, and one nobody designed for says so with its stack
        catch (Exception failure)
#pragma warning restore CA1031
        {
            return await FailedAsync(failure).ConfigureAwait(false);
        }
    }

    /// <summary>The build's informational version (<c>0.1.0-alpha.5+…</c>), what <c>--version</c> prints.</summary>
    internal static string InformationalVersion =>
        typeof(CliApp).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(CliApp).Assembly.GetName().Version?.ToString()
        ?? "unknown";

    // The framework's exception handler would print a stack and exit 1 for what is often the command's fault; fathom
    // maps failures itself. Signals are the process's (Program): it cancels the token this is given, which every
    // command reads, so the framework registers none of its own.
    private static InvocationConfiguration Invocation(TextWriter output) => new()
    {
        Output = output,
        Error = output,
        EnableDefaultExceptionHandler = false,
        ProcessTerminationTimeout = null,
    };

    /// <summary>One failure, as the line it is told with and the code it means.</summary>
    private async Task<int> FailedAsync(int code, string message)
    {
        await _error.WriteLineAsync($"fathom: {message}").ConfigureAwait(false);
        return code;
    }

    /// <summary>
    /// A failure that reached the boundary: one line and its code -- or, for one nobody designed for, the line, the
    /// stack and the internal-error code, so a bug is reported as a bug and never as the target's fault or the caller's.
    /// </summary>
    private async Task<int> FailedAsync(Exception failure)
    {
        int code = CliExit.Of(failure);
        if (code != CliExit.Internal) return await FailedAsync(code, CliExit.Describe(failure)).ConfigureAwait(false);

        await _error.WriteLineAsync($"fathom: internal error: {failure.GetType().Name}: {failure.Message}").ConfigureAwait(false);
        await _error.WriteLineAsync(failure.ToString()).ConfigureAwait(false);
        await _error.WriteLineAsync("fathom: this is a bug in fathom, not in the command: please report it with the command and the lines above").ConfigureAwait(false);
        return code;
    }

    /// <summary>
    /// Every parse error, one line each, then where the usage is: the command's fault, so 2. A dash word the
    /// parser could not place is an option nobody has, and says so -- the old spelling's replacement where it
    /// has one -- in place of the parser's "Unrecognized command or argument"; a word where a command belongs is
    /// one mistake, said once, with the commands it is near.
    /// </summary>
    private async Task<int> ParseErrorsAsync(ParseResult parse)
    {
        Command command = parse.CommandResult.Command;
        string[] unplaced = [.. parse.UnmatchedTokens.Where(token => token.Length > 1 && token[0] == '-')];
        // The parser says three things of `fathom wlak host system` -- no command was given, and each word after
        // is unrecognised -- where the operator made one mistake: the first word is no command.
        string? mistyped = command.Subcommands.Count > 0 && parse.UnmatchedTokens is [{ } first, ..] && !unplaced.Contains(first) ? first : null;
        IEnumerable<string> messages = mistyped is not null
            ? unplaced.Select(CliSyntax.NotAnOption).Append(command == _syntax.Root ? $"'{mistyped}' is not a command" : $"'{mistyped}' is not a command of {_syntax.Usage(command)}")
            : unplaced.Select(CliSyntax.NotAnOption)
                .Concat(parse.Errors.Select(error => error.Message).Where(message => !unplaced.Any(token => message.Contains($"'{token}'", StringComparison.Ordinal))));
        foreach (string message in messages.Distinct(StringComparer.Ordinal))
            await _error.WriteLineAsync($"fathom: {message}").ConfigureAwait(false);

        // The framework's own typo corrections: the commands and options a word that matched nothing is near. Its
        // action also prints the errors and the whole help, which are said above and pointed to below.
        if (parse.Action is ParseErrorAction corrections)
        {
            corrections.ShowHelp = false;
            corrections.ShowTypoCorrections = true;
            using var near = new StringWriter();
            await parse.InvokeAsync(new InvocationConfiguration { Output = near, Error = TextWriter.Null }, CancellationToken.None).ConfigureAwait(false);
            foreach (string line in near.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                await _error.WriteLineAsync(line).ConfigureAwait(false);
        }

        await _error.WriteLineAsync($"see: {_syntax.Usage(command)} --help").ConfigureAwait(false);
        return CliExit.Usage;
    }
}
