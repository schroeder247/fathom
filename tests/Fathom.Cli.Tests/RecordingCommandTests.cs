// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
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
