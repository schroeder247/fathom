// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Text;
using Fathom.Snmp;
using Microsoft.Extensions.Logging.Testing;
using Xunit;

namespace Fathom.Cli.Tests;

/// <summary>
/// <b>What the process's own streams do</b>, which only the binary shows: a walk whose reader closes the pipe stops
/// asking the target, standard output is UTF-8 whatever the locale says, and <c>--verbose</c> puts the wire on stderr.
/// </summary>
public sealed class ProcessStreamTests
{
    /// <summary>
    /// <c>fathom walk host 1.3.6.1 | head -1</c>: head has its line and closes the pipe. The walk ends there -- it
    /// does not read the rest of the target into a pipe nobody reads -- and ends as head's other producers do,
    /// successfully and with nothing said.
    /// </summary>
    [Fact]
    public async Task A_walk_whose_reader_closes_the_pipe_stops_asking_the_target_and_exits_quietly()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows' console stream gives no error for a closed pipe to act on");
        const int Objects = 20_000;                    // at a page size of one, a walk of all of it is as many requests
        var agent = new Counting(new SnmpAgent(SnmpVariableSet.From(
            [.. Enumerable.Range(1, Objects).Select(i => new Varbind(Oid.Parse($"1.3.6.1.4.1.64002.1.{i}"), SnmpValue.Integer(i)))], SnmpMib.Default)));
        await using ISnmpListener device = agent.Serve();
        using CliProcess fathom = CliProcess.Start(null, "walk", device.EndPoint.ToString(), "1.3.6.1.4.1.64002", "--page-size", "1");

        string? first = await fathom.OutputText.ReadLineAsync(TestContext.Current.CancellationToken);
        fathom.OutputText.Close();
        (int code, string error) = await fathom.ExitAsync();

        Assert.Equal("enterprises.64002.1.1 = 1", first);
        Assert.Equal(0, code);
        Assert.Equal("", error);
        Assert.InRange(agent.Requests, 1, Objects / 2);
    }

    /// <summary>
    /// A locale that names another charset (a cron job's, an old server's) does not change what a pipe carries: UTF-8,
    /// with no byte-order mark in front of the first record.
    /// </summary>
    [Fact]
    public async Task Standard_output_is_utf8_without_a_byte_order_mark_whatever_the_locale()
    {
        await using ISnmpListener device = SnmpVariableSet.From(
            [new Varbind(Oid.Parse("1.3.6.1.2.1.1.6.0"), SnmpValue.OctetString(Encoding.UTF8.GetBytes("Zürich, Gebäude 4")))], SnmpMib.Default).Serve();
        using CliProcess fathom = CliProcess.Start(
            new Dictionary<string, string?> { ["LANG"] = "de_CH.ISO-8859-1", ["LC_ALL"] = "de_CH.ISO-8859-1" },
            "get", device.EndPoint.ToString(), "sysLocation.0");

        using var bytes = new MemoryStream();
        await fathom.Output.CopyToAsync(bytes, TestContext.Current.CancellationToken);
        (int code, string error) = await fathom.ExitAsync();

        Assert.True(code == 0, error);
        Assert.Equal(Encoding.UTF8.GetBytes("sysLocation.0 = Zürich, Gebäude 4" + Environment.NewLine), bytes.ToArray());
    }

    /// <summary>The wire is quiet by default, since a read's outcome is its output; <c>--verbose</c> is how an operator sees what was asked and answered.</summary>
    [Fact]
    public async Task Verbose_logs_the_wire_to_stderr_and_leaves_stdout_the_samples()
    {
        // The agent's own log beside the command's: on Windows CI (101c66d) every request went unanswered once, and the
        // command's --verbose says what it sent, not whether the agent heard it (1604 answered, 1605 declined).
        var heard = new FakeLogCollector();
        await using ISnmpListener device = SnmpVariableSet.From(
            [new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1"u8.ToArray()))], SnmpMib.Default).Serve(logger: new FakeLogger(heard, "agent"));
        using CliProcess fathom = CliProcess.Start(null, "get", device.EndPoint.ToString(), "sysName.0", "--verbose");

        string output = await fathom.OutputText.ReadToEndAsync(TestContext.Current.CancellationToken);
        (int code, string error) = await fathom.ExitAsync();

        if (code != 0) Assert.Fail($"{error}\nat {device.EndPoint}, {await AgentLog.SaidAsync(heard, device.EndPoint.Port)}");
        Assert.Equal("sysName.0 = core-1", output.Trim());
        Assert.Contains("Fathom.Wire", error, StringComparison.Ordinal);
        Assert.Contains("GetRequest", error, StringComparison.Ordinal);
        Assert.DoesNotContain("\u001b[", error, StringComparison.Ordinal);            // stderr is a pipe here: no colour codes in it
    }

    /// <summary>
    /// <b><c>fathom serve --verbose</c> logs what it answered and what it declined.</b> Its help says each request and
    /// each answer; the agent was served with no logger, so --verbose said nothing, and a manager that got no answer
    /// had no trace at the agent's end. Now each request answered (1604) and declined (1605) is on stderr -- the
    /// declined one being how a wrong community looks from the agent -- and the community is never in it.
    /// </summary>
    [Fact]
    public async Task Serve_verbose_logs_each_request_it_answered_and_declined_without_the_community()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "the served process is stopped with a signal, sent with kill, which Windows has none of");
        string recording = Path.Combine(Directory.CreateTempSubdirectory("fathom-cli-serve-").FullName, "edge-1.snmprec");
        File.WriteAllText(recording, "1.3.6.1.2.1.1.5.0|4|edge-1\n");
        int port;
        using (var probe = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0)))
            port = ((System.Net.IPEndPoint)probe.Client.LocalEndPoint!).Port;
        string at = $"127.0.0.1:{port}";
        using CliProcess fathom = CliProcess.Start(null, "serve", recording, "--listen", at, "--community", "s3cret-lab", "--verbose");

        int read = -1;
        for (int attempt = 0; attempt < 20 && read != 0; attempt++)
            (read, _, _) = await Cli.RunAsync("get", at, "sysName", "--community", "s3cret-lab", "--timeout", "1s", "--retries", "0");
        (int guessed, _, _) = await Cli.RunAsync("get", at, "sysName", "--community", "a-guess", "--timeout", "1s", "--retries", "0");
        fathom.Signal("INT");
        (_, string said) = await fathom.ExitAsync();

        Assert.Equal(0, read);
        Assert.Equal(3, guessed);
        Assert.Contains("[1604] GetRequest from 127.0.0.1", said, StringComparison.Ordinal);
        Assert.Contains("[1605] GetRequest from 127.0.0.1", said, StringComparison.Ordinal);
        Assert.DoesNotContain("s3cret-lab", said, StringComparison.Ordinal);
        Assert.DoesNotContain("a-guess", said, StringComparison.Ordinal);
    }

    /// <summary>
    /// <c>{ fathom get a sysName; fathom get b sysName; } &gt; f</c>: two commands share the file's descriptor, and the second
    /// writes after the first, as two of any program do. A stream with an offset of its own wrote over the first's lines.
    /// </summary>
    [Fact]
    public async Task Two_commands_into_one_file_write_one_after_the_other()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "one descriptor shared by two commands is sh's");
        await using ISnmpListener first = Named("the-first-core"), second = Named("core-2");
        string file = Path.Combine(Directory.CreateTempSubdirectory("fathom-cli-redirect-").FullName, "two.txt");
        string fathom = $"'{(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host ? host : "dotnet")}' '{Path.Combine(AppContext.BaseDirectory, "fathom.dll")}'";
        using var shell = System.Diagnostics.Process.Start("sh", ["-c", $"{{ {fathom} get {first.EndPoint} sysName; {fathom} get {second.EndPoint} sysName; echo done; }} > '{file}'"]);

        await shell.WaitForExitAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["sysName.0 = the-first-core", "sysName.0 = core-2", "done"], await File.ReadAllLinesAsync(file, TestContext.Current.CancellationToken));

        static ISnmpListener Named(string name)
            => SnmpVariableSet.From([new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString(Encoding.UTF8.GetBytes(name)))], SnmpMib.Default).Serve();
    }
}
