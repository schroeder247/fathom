// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Text.RegularExpressions;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Cli.Tests;

/// <summary>
/// <b><c>fathom snapshot</c> and <c>fathom serve</c></b>: a device recorded as <c>.snmprec</c>, and the recording
/// answering as the device did, so a real device becomes a fixture.
/// </summary>
public sealed partial class RecordingCommandTests
{
    private static SnmpVariableSet Device() => SnmpVariableSet.From(
    [
        new Varbind(Oid.Parse("1.3.6.1.2.1.1.1.0"), SnmpValue.OctetString("Acme edge switch"u8.ToArray())),
        new Varbind(Oid.Parse("1.3.6.1.2.1.1.3.0"), SnmpValue.TimeTicks(4242)),
        new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("edge-1"u8.ToArray())),
    ], SnmpMib.Default);

    [Fact]
    public async Task A_device_recorded_to_a_file_is_served_and_read_back_as_it_was()
    {
        await using ISnmpListener device = Device().Serve();
        string recording = Path.Combine(Directory.CreateTempSubdirectory("fathom-cli-snmprec-").FullName, "edge-1.snmprec");

        (int recorded, _, string said) = await Cli.RunAsync("snapshot", device.EndPoint.ToString(), "--out", recording);

        Assert.Equal(0, recorded);
        Assert.Contains("3 object(s)", said, StringComparison.Ordinal);
        Assert.Contains("1.3.6.1.2.1.1.5.0|4|edge-1", File.ReadAllLines(recording));

        // Played back: served by the CLI until cancelled, read by the CLI.
        using var stop = new CancellationTokenSource();
        var output = new StringWriter();
        var error = new SynchronizedWriter();
        Task<int> serving = new CliApp(output, error).RunAsync(["serve", recording, "--listen", "127.0.0.1:0"], stop.Token);
        Assert.True(await Eventually.TrueAsync(() => Serving().IsMatch(error.Text)), error.Text);
        string at = Serving().Match(error.Text).Groups["at"].Value;

        (int read, string value, _) = await Cli.RunAsync("get", at, "sysName.0");
        stop.Cancel();

        Assert.Equal(0, read);
        Assert.Equal("sysName.0 = edge-1", value.Trim());
        Assert.Equal(0, await serving);
    }

    [Fact]
    public async Task Without_out_the_recording_is_written_to_standard_output()
    {
        await using ISnmpListener device = Device().Serve();

        (int code, string output, _) = await Cli.RunAsync("snapshot", device.EndPoint.ToString(), "1.3.6.1.2.1.1");

        Assert.Equal(0, code);
        Assert.Equal(["1.3.6.1.2.1.1.1.0|4|Acme edge switch", "1.3.6.1.2.1.1.3.0|67|4242", "1.3.6.1.2.1.1.5.0|4|edge-1"], output.TrimEnd('\n').Split('\n'));
    }

    private static string Recorded()
    {
        string recording = Path.Combine(Directory.CreateTempSubdirectory("fathom-cli-agentx-").FullName, "edge-1.snmprec");
        File.WriteAllLines(recording, ["1.3.6.1.2.1.1.1.0|4|Acme edge switch", "1.3.6.1.2.1.1.5.0|4|edge-1"]);
        return recording;
    }

    [Fact]
    public async Task A_recording_served_as_an_AgentX_master_answers_for_its_subagents_too()
    {
        string recording = Recorded();
        using var stop = new CancellationTokenSource();
        var error = new SynchronizedWriter();
        Task<int> serving = new CliApp(new StringWriter(), error).RunAsync(["serve", recording, "--listen", "127.0.0.1:0", "--agentx-master", "tcp:127.0.0.1:0"], stop.Token);
        Assert.True(await Eventually.TrueAsync(() => Serving().IsMatch(error.Text) && Master().IsMatch(error.Text)), error.Text);
        string at = Serving().Match(error.Text).Groups["at"].Value;

        using var subagent = new SnmpAgentXSubagent("acme", new SnmpAgent(SnmpVariableSet.From([new Varbind(Oid.Parse("1.3.6.1.4.1.99999.1.0"), SnmpValue.OctetString("from a subagent"u8.ToArray()))])),
            new SnmpAgentXSubagentOptions { Master = Master().Match(error.Text).Groups["master"].Value, Subtrees = { "1.3.6.1.4.1.99999" } });
        await subagent.StartAsync(CancellationToken.None);
        try
        {
            Assert.True(await Eventually.TrueAsync(() => subagent.Registered.Count == 1));
            (int read, string value, _) = await Cli.RunAsync("get", at, "sysName.0", "1.3.6.1.4.1.99999.1.0");

            Assert.Equal(0, read);
            Assert.Equal(["sysName.0 = edge-1", "enterprises.99999.1.0 = from a subagent"], Cli.Lines(value));
        }
        finally
        {
            await subagent.StopAsync(CancellationToken.None);
            stop.Cancel();
        }
        Assert.Equal(0, await serving);
    }

    [Fact]
    public async Task A_recording_served_into_a_master_is_part_of_its_tree()
    {
        string recording = Recorded();
        using var master = new SnmpAgentXMaster(new SnmpAgentXMasterOptions { Listen = { "tcp:127.0.0.1:0" } });
        await master.StartAsync(CancellationToken.None);
        using var stop = new CancellationTokenSource();
        var error = new SynchronizedWriter();
        string address = $"tcp:127.0.0.1:{((System.Net.IPEndPoint)master.Endpoints[0]).Port}";
        Task<int> serving = new CliApp(new StringWriter(), error).RunAsync(["serve", recording, "--subagent-of", address, "--subtree", "system"], stop.Token);
        try
        {
            Assert.True(await Eventually.TrueAsync(() => error.Text.Contains("the master registered 1 of 1 subtree(s)", StringComparison.Ordinal)), error.Text);
            ISnmpAgent extended = master.Extend(new SnmpAgent(SnmpVariableSet.Empty()));
            SnmpMessage? answer = await extended.HandleAsync(
                new SnmpMessage { Version = SnmpVersion.V2c, Community = "public", Pdu = new Pdu { Type = PduType.GetRequest, Varbinds = [new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.Null)] } },
                new SnmpRequestContext { SecurityModel = 2, SecurityName = "public" });

            Assert.Equal(SnmpValue.OctetString("edge-1"u8.ToArray()), answer!.Pdu.Varbinds[0].Value);
            Assert.Equal($"fathom serve edge-1.snmprec", Assert.Single(master.Sessions).Description);
        }
        finally
        {
            stop.Cancel();
            Assert.Equal(0, await serving);
            await master.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task Serving_into_a_master_names_what_it_registers()
    {
        (int code, _, string error) = await Cli.RunAsync("serve", Recorded(), "--subagent-of", "unix:/var/agentx/master");

        Assert.Equal(2, code);
        Assert.Contains("--subtree", error, StringComparison.Ordinal);
    }

    [GeneratedRegex(@"AgentX master at (?<master>\S+):")]
    private static partial Regex Master();

    [GeneratedRegex(@"serving \d+ object\(s\) from \S+ at (?<at>\S+) ")]
    private static partial Regex Serving();

    // The serve runs beside the test, which reads what it has said so far.
    private sealed class SynchronizedWriter : StringWriter
    {
        private readonly System.Threading.Lock _gate = new();

        public string Text { get { lock (_gate) return ToString(); } }

        public override void Write(char value) { lock (_gate) base.Write(value); }

        public override void Write(string? value) { lock (_gate) base.Write(value); }

        public override Task WriteAsync(string? value) { lock (_gate) base.Write(value); return Task.CompletedTask; }

        public override Task WriteLineAsync(string? value) { lock (_gate) base.WriteLine(value); return Task.CompletedTask; }
    }
}
