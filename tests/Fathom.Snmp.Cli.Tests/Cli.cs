// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using Xunit;

namespace Fathom.Cli.Tests;

/// <summary>
/// Runs <c>fathom</c> in-process, so the surface under test is the one the binary runs. The environment is an
/// empty map unless a test gives one, so a passphrase variable set on the machine running the suite never
/// reaches a test; the terminal is none (a pipe, a script) unless a test scripts one; and the per-user
/// configuration is looked for in an empty folder, never in the developer's own.
/// </summary>
internal static class Cli
{
    /// <summary>Where a run looks for a per-user configuration unless a test says otherwise: a folder that holds none.</summary>
    public static string NoUserConfiguration { get; } = Directory.CreateTempSubdirectory("fathom-cli-no-user-config-").FullName;

    public static Task<(int Code, string Out, string Error)> RunAsync(params string[] args)
        => RunAsync(CliTerminal.None, new Dictionary<string, string>(), args);

    public static Task<(int Code, string Out, string Error)> RunAsync(
        CliTerminal terminal, IReadOnlyDictionary<string, string> environment, params string[] args)
        => RunAsync(terminal, environment, NoUserConfiguration, TestContext.Current.CancellationToken, args);

    /// <summary>Run with a list of targets on standard input, for a command whose target is <c>-</c>.</summary>
    public static Task<(int Code, string Out, string Error)> RunWithInputAsync(string input, params string[] args)
        => RunAsync(CliTerminal.None, new Dictionary<string, string>(), NoUserConfiguration, args, new StringReader(input), TestContext.Current.CancellationToken);

    /// <summary>Run with everything a process would be given: who to ask, the environment, where the per-user configuration is, and what ends it.</summary>
    public static Task<(int Code, string Out, string Error)> RunAsync(
        CliTerminal terminal, IReadOnlyDictionary<string, string> environment, string userConfiguration, CancellationToken cancellationToken, params string[] args)
        => RunAsync(terminal, environment, userConfiguration, args, input: null, cancellationToken);

    private static async Task<(int Code, string Out, string Error)> RunAsync(
        CliTerminal terminal, IReadOnlyDictionary<string, string> environment, string userConfiguration, string[] args, TextReader? input, CancellationToken cancellationToken)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        int code = await new CliApp(output, error, terminal, name => environment.GetValueOrDefault(name), userConfiguration: userConfiguration, input: input)
            .RunAsync(args, cancellationToken);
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

/// <summary>
/// The built <c>fathom</c>, started as a child process: for what only a process has -- a signal, a pipe whose reader
/// closes it, the bytes its streams carry, the log the console provider writes to the process's own stderr. Its MIB
/// caches are the suite's, and its environment the suite's own without the variables fathom reads -- so a passphrase
/// or a default configuration on the machine running the suite never reaches it. A per-user configuration on that
/// machine is still read (the platform says where it is, not the environment); no test here depends on there being none.
/// </summary>
internal sealed class CliProcess : IDisposable
{
    private readonly Process _process;
    private readonly Task<string> _error;

    private CliProcess(Process process)
    {
        _process = process;
        _error = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>Start <c>fathom</c> with <paramref name="args"/>; a <see langword="null"/> value removes a variable.</summary>
    public static CliProcess Start(IReadOnlyDictionary<string, string?>? environment, params string[] args)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host ? host : "dotnet")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "fathom.dll"));
        foreach (string arg in args) start.ArgumentList.Add(arg);
        foreach (string variable in (string[])["FATHOM_CONFIG", "FATHOM_COMMUNITY", "FATHOM_AUTH_PASSPHRASE", "FATHOM_PRIV_PASSPHRASE", "NO_COLOR"])
            start.Environment.Remove(variable);
        start.Environment["FATHOM_MIBS_HOME"] = MibCaches.Home;
        foreach ((string name, string? value) in environment ?? new Dictionary<string, string?>())
        {
            if (value is null) start.Environment.Remove(name);
            else start.Environment[name] = value;
        }

        return new CliProcess(Process.Start(start) ?? throw new InvalidOperationException("fathom did not start"));
    }

    /// <summary>The child's standard output, as bytes.</summary>
    public Stream Output => _process.StandardOutput.BaseStream;

    /// <summary>The child's standard output, as text.</summary>
    public StreamReader OutputText => _process.StandardOutput;

    /// <summary>Send the child a signal by name (<c>INT</c>, <c>TERM</c>), as a shell's <c>kill</c> does.</summary>
    public void Signal(string name)
    {
        using Process kill = Process.Start("kill", [$"-{name}", _process.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        kill.WaitForExit();
    }

    /// <summary>The child's exit code and everything it wrote to standard error, once it has exited.</summary>
    public async Task<(int Code, string Error)> ExitAsync()
    {
        try
        {
            await _process.WaitForExitAsync(TestContext.Current.CancellationToken).WaitAsync(Eventually.Patience, TestContext.Current.CancellationToken);
        }
        catch (TimeoutException)
        {
            // A child that did not exit says what it had said by then: killed, its standard error ends and can be read.
            _process.Kill(entireProcessTree: true);
            await _process.WaitForExitAsync(CancellationToken.None);
            throw new TimeoutException($"fathom did not exit within {Eventually.Patience}; it had written to standard error: '{await _error}'");
        }

        return (_process.ExitCode, await _error);
    }

    public void Dispose()
    {
        if (!_process.HasExited) _process.Kill(entireProcessTree: true);
        _process.Dispose();
    }
}
