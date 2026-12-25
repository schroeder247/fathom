// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Cli.Tests;

/// <summary>
/// <b><c>fathom trap send</c> and <c>fathom trap listen</c> are <c>Send-SnmpTrap</c> and <c>Receive-SnmpTrap</c></b> (beta NET-001:
/// the CLI could neither send nor receive a notification, so a network admin kept snmptrap and snmptrapd beside it). A
/// trap names its notification and payload by the MIB, as a set does; the receiver prints each notification as it
/// arrives, acknowledging informs, until Ctrl-C or <c>--first</c> have arrived.
/// </summary>
public sealed partial class NotificationTests
{
    [Fact]
    public async Task A_trap_carries_its_notification_and_payload_typed_by_the_MIB()
    {
        await using var manager = new UdpSnmpNotificationReceiver(new IPEndPoint(IPAddress.Loopback, 0));

        (int code, string output, string error) = await Cli.RunAsync(
            "trap", "send", manager.EndPoint.ToString(), "linkDown", "ifIndex.2", "2", "ifAdminStatus.2", "up", "ifOperStatus.2", "down");

        Assert.True(code == 0, error);
        Assert.Empty(output);                                                    // a send prints nothing, as snmptrap does
        SnmpNotification heard = await manager.FirstAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(Eventually.Patience, TestContext.Current.CancellationToken);
        Assert.Equal(PduType.TrapV2, heard.Kind);
        Assert.Equal(SnmpMib.Default.Resolve("linkDown").Oid, heard.TrapOid);
        Assert.Equal(
            [SnmpValue.Integer(2), SnmpValue.Integer(1), SnmpValue.Integer(2)],
            heard.Varbinds.Select(varbind => varbind.Value));
        Assert.Equal(SnmpMib.Default.Resolve("ifOperStatus.2").Oid, heard.Varbinds[2].Oid);
    }

    [Fact]
    public async Task What_traps_hears_it_prints_and_an_inform_it_acknowledges()
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var output = new SynchronizedWriter();
        var error = new SynchronizedWriter();
        Task<int> receiving = new CliApp(output, error).RunAsync(["trap", "listen", "--listen", "127.0.0.1:0", "--first", "2", "--output", "jsonl"], stop.Token);
        Assert.True(await Eventually.TrueAsync(() => Receiving().IsMatch(error.Text)), error.Text);
        string at = Receiving().Match(error.Text).Groups["at"].Value;

        (int sent, _, string said) = await Cli.RunAsync("trap", "send", at, "coldStart");
        Assert.True(sent == 0, said);
        (int acknowledged, _, said) = await Cli.RunAsync("trap", "send", at, "linkUp", "ifIndex.3", "3", "--inform");
        Assert.True(acknowledged == 0, said);                                    // the receiver answered the inform

        Assert.Equal(0, await receiving.WaitAsync(Eventually.Patience, TestContext.Current.CancellationToken));   // --first 2 ends it
        JsonElement[] heard = [.. Cli.Lines(output.Text).Select(line => JsonElement.Parse(line))];
        Assert.Equal(["coldStart", "linkUp"], heard.Select(record => record.GetProperty("notification").GetString()));
        Assert.Equal(["trap", "inform"], heard.Select(record => record.GetProperty("kind").GetString()));
        Assert.Equal("2c", heard[1].GetProperty("version").GetString());
        Assert.Equal("ifIndex.3 = 3", heard[1].GetProperty("payload").GetString());
        Assert.DoesNotContain("public", output.Text, StringComparison.Ordinal);    // a community is a credential, never printed
    }

    [Fact]
    public async Task An_inform_nobody_acknowledges_is_a_failure_naming_the_manager()
    {
        // A port with nothing listening: the inform is retransmitted, then given up on.
        using var socket = new System.Net.Sockets.UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        string silent = socket.Client.LocalEndPoint!.ToString()!;

        (int code, _, string error) = await Cli.RunAsync("trap", "send", silent, "coldStart", "--inform", "--timeout", "200ms", "--retries", "0");

        Assert.Equal(CliExit.NoAnswer, code);
        Assert.Contains($"{silent} did not acknowledge the inform", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ifIndex.2")]                                                  // an object with no value
    [InlineData("ifOperStatus.2", "sideways")]                                 // a label the enumeration does not name
    [InlineData("thereIsNoSuchObject.0", "1")]                                 // a name nothing defines
    public async Task A_payload_that_cannot_be_typed_is_refused_before_anything_is_sent(params string[] payload)
    {
        await using var manager = new UdpSnmpNotificationReceiver(new IPEndPoint(IPAddress.Loopback, 0));

        (int code, _, string error) = await Cli.RunAsync(["trap", "send", manager.EndPoint.ToString(), "linkDown", .. payload]);

        Assert.NotEqual(0, code);
        Assert.StartsWith("fathom: ", error, StringComparison.Ordinal);
        using var waited = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await manager.FirstAsync(waited.Token));
    }

    [Fact]
    public async Task A_receiver_the_configuration_declares_is_the_one_traps_reads()
    {
        string configuration = Path.Combine(Directory.CreateTempSubdirectory("fathom-cli-receivers-").FullName, "fathom.yaml");
        await File.WriteAllTextAsync(configuration, """
            Fathom:
              Receivers:
                nms:
                  Bind: 127.0.0.1:0
            """, TestContext.Current.CancellationToken);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var output = new SynchronizedWriter();
        var error = new SynchronizedWriter();
        Task<int> receiving = new CliApp(output, error).RunAsync(["trap", "listen", "--config", configuration], stop.Token);
        Assert.True(await Eventually.TrueAsync(() => Receiving().IsMatch(error.Text)), error.Text);
        Assert.Contains("receiving on nms at 127.0.0.1:", error.Text, StringComparison.Ordinal);

        (int sent, _, string said) = await Cli.RunAsync("trap", "send", Receiving().Match(error.Text).Groups["at"].Value, "coldStart");
        Assert.True(sent == 0, said);
        Assert.True(await Eventually.TrueAsync(() => output.Text.Contains("trap coldStart", StringComparison.Ordinal)), output.Text);

        stop.Cancel();                                                           // Ctrl-C ends it, and that is success
        Assert.Equal(0, await receiving);
    }

    /// <summary>A trap says an address; the config knows whose it is, and an address two of its targets share is neither's.</summary>
    [Theory]
    [InlineData("sw-1: { Address: 127.0.0.1 }", "sw-1 (127.0.0.1:")]
    [InlineData("sw-1: { Address: 127.0.0.1 }, sw-2: { Address: \"127.0.0.1:1161\" }", "127.0.0.1:")]
    public async Task A_trap_from_a_target_of_the_config_says_its_name(string targets, string from)
    {
        string configuration = Path.Combine(Directory.CreateTempSubdirectory("fathom-cli-senders-").FullName, "fathom.yaml");
        await File.WriteAllTextAsync(configuration, $$"""
            Fathom:
              Environments:
                campus:
                  Targets: { {{targets}} }
            """, TestContext.Current.CancellationToken);
        var output = new SynchronizedWriter();
        var error = new SynchronizedWriter();
        Task<int> receiving = new CliApp(output, error).RunAsync(["trap", "listen", "--listen", "127.0.0.1:0", "--first", "1", "--config", configuration], TestContext.Current.CancellationToken);
        Assert.True(await Eventually.TrueAsync(() => Receiving().IsMatch(error.Text)), error.Text);

        (int sent, _, string said) = await Cli.RunAsync("trap", "send", Receiving().Match(error.Text).Groups["at"].Value, "coldStart");
        Assert.True(sent == 0, said);

        Assert.Equal(0, await receiving);
        Assert.StartsWith(from, output.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_stream_of_notifications_is_never_one_array()
    {
        (int code, _, string error) = await Cli.RunAsync("trap", "listen", "--listen", "127.0.0.1:0", "--output", "json");

        Assert.Equal(CliExit.Usage, code);
        Assert.Contains("trap listen is a stream", error, StringComparison.Ordinal);
    }

    [GeneratedRegex(@"receiving on \S+ at (?<at>\S+) ")]
    private static partial Regex Receiving();

    // The receiver runs beside the test, which reads what it has said so far.
    private sealed class SynchronizedWriter : StringWriter
    {
        private readonly System.Threading.Lock _gate = new();

        public string Text { get { lock (_gate) return ToString(); } }

        public override void Write(char value) { lock (_gate) base.Write(value); }

        public override void Write(string? value) { lock (_gate) base.Write(value); }

        public override Task WriteAsync(string? value) { lock (_gate) base.Write(value); return Task.CompletedTask; }

        public override Task WriteLineAsync(string? value) { lock (_gate) base.WriteLine(value); return Task.CompletedTask; }

        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
