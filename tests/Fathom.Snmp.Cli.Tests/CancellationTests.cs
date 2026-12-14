// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Net.Sockets;
using Xunit;

namespace Fathom.Cli.Tests;

/// <summary>
/// <b>Ctrl-C ends a command, quietly.</b> A command that is interrupted says nothing more -- no stack, no error line --
/// and exits with the shell's code for the signal that ended it: 130 for SIGINT, 143 for SIGTERM. A question on the
/// terminal ends with it, at once, without waiting for Enter.
/// </summary>
public sealed class CancellationTests : IDisposable
{
    // An address that takes every request and answers none: a read of it is in flight for as long as its timeout.
    private readonly UdpClient _silent = new(new IPEndPoint(IPAddress.Loopback, 0));

    public void Dispose() => _silent.Dispose();

    private string Silent => $"127.0.0.1:{((IPEndPoint)_silent.Client.LocalEndPoint!).Port}";

    [Fact]
    public async Task A_read_cancelled_in_flight_exits_130_and_says_nothing()
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        Task<(int Code, string Out, string Error)> run = Cli.RunAsync(CliTerminal.None, new Dictionary<string, string>(), Cli.NoUserConfiguration, stop.Token,
            "get", Silent, "sysName", "--timeout", "60s", "--retries", "0");
        await _silent.ReceiveAsync(TestContext.Current.CancellationToken);              // the request is out
        await stop.CancelAsync();
        (int code, string output, string error) = await run.WaitAsync(Eventually.Patience, TestContext.Current.CancellationToken);

        Assert.Equal(130, code);
        Assert.Equal("", output);
        Assert.Equal("", error);
    }

    [Theory]
    [InlineData("walk")]
    [InlineData("table")]
    [InlineData("snapshot")]
    [InlineData("probe")]
    public async Task Every_command_that_reaches_a_target_ends_the_same_way(string command)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        string[] args = command is "probe" or "snapshot" ? [command, Silent, "--timeout", "60s", "--retries", "0"] : [command, Silent, "ifTable", "--timeout", "60s", "--retries", "0"];

        Task<(int Code, string Out, string Error)> run = Cli.RunAsync(CliTerminal.None, new Dictionary<string, string>(), Cli.NoUserConfiguration, stop.Token, args);
        await _silent.ReceiveAsync(TestContext.Current.CancellationToken);
        await stop.CancelAsync();
        (int code, _, string error) = await run.WaitAsync(Eventually.Patience, TestContext.Current.CancellationToken);

        Assert.Equal(130, code);
        Assert.Equal("", error);
    }

    /// <summary>The <c>[y/N]</c> question is a blocking read of the console, which no token ends; the command must not wait on it.</summary>
    [Fact]
    public async Task A_question_ends_at_once_when_the_command_is_cancelled()
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var never = new ManualResetEventSlim();
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var waiting = new CliTerminal(() => { asked.SetResult(); never.Wait(); return null; }, null);

        try
        {
            Task<(int Code, string Out, string Error)> run = Task.Run(() => Cli.RunAsync(waiting, new Dictionary<string, string>(), Cli.NoUserConfiguration, stop.Token,
                "set", Silent, "sysLocation", "rack 9"), TestContext.Current.CancellationToken);
            await asked.Task.WaitAsync(Eventually.Patience, TestContext.Current.CancellationToken);
            await stop.CancelAsync();
            (int code, string output, string error) = await run.WaitAsync(Eventually.Patience, TestContext.Current.CancellationToken);

            Assert.Equal(130, code);
            Assert.Equal("", output);
            Assert.EndsWith("[y/N] ", error, StringComparison.Ordinal);            // the question, and nothing after it
        }
        finally
        {
            never.Set();
        }
    }

    [Fact]
    public async Task A_passphrase_prompt_ends_at_once_when_the_command_is_cancelled()
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var never = new ManualResetEventSlim();
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var waiting = new CliTerminal(() => null, () => { asked.SetResult(); never.Wait(); return null; });

        try
        {
            Task<(int Code, string Out, string Error)> run = Task.Run(() => Cli.RunAsync(waiting, new Dictionary<string, string>(), Cli.NoUserConfiguration, stop.Token,
                "get", Silent, "sysName", "--user", "ops", "--auth-protocol", "SHA-256"), TestContext.Current.CancellationToken);
            await asked.Task.WaitAsync(Eventually.Patience, TestContext.Current.CancellationToken);
            await stop.CancelAsync();
            (int code, string output, _) = await run.WaitAsync(Eventually.Patience, TestContext.Current.CancellationToken);

            Assert.Equal(130, code);
            Assert.Equal("", output);
        }
        finally
        {
            never.Set();
        }
    }

    /// <summary>The binary itself, sent the signal a terminal's Ctrl-C and a supervisor's stop send.</summary>
    [Theory]
    [InlineData("INT", 130)]
    [InlineData("TERM", 143)]
    public async Task A_signal_ends_the_process_with_the_shell_s_code_for_it_and_no_stack(string signal, int expected)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "signals are sent with kill, which Windows has none of");
        using CliProcess fathom = CliProcess.Start(null, "walk", Silent, "1.3.6.1", "--timeout", "60s", "--retries", "0");
        await _silent.ReceiveAsync(TestContext.Current.CancellationToken);

        fathom.Signal(signal);
        (int code, string error) = await fathom.ExitAsync();

        Assert.Equal(expected, code);
        Assert.Equal("", error);
        Assert.Equal("", await fathom.OutputText.ReadToEndAsync(TestContext.Current.CancellationToken));
    }
}
