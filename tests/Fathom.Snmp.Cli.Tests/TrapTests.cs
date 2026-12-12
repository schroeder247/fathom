// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Cli.Tests;

/// <summary>
/// <b><c>fathom trap</c> is <c>Send-SnmpTrap</c>:</b> a notification by its MIB name, sent to a manager (UDP 162 unless an
/// address says otherwise), its varbinds as object–value pairs typed by the MIB as <c>set</c>'s are; <c>--inform</c>
/// waits for the manager's acknowledgement, retransmitting as the target's retries say, and exits with no answer when
/// none comes. Everything is checked before anything is sent.
/// </summary>
public sealed class TrapTests
{
    private static readonly Oid LinkDown = Oid.Parse("1.3.6.1.6.3.1.1.5.3");
    private static readonly Oid ColdStart = Oid.Parse("1.3.6.1.6.3.1.1.5.1");

    private static async Task<SnmpNotification> NextAsync(UdpSnmpNotificationReceiver receiver)
    {
        using var within = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        within.CancelAfter(TimeSpan.FromSeconds(10));
        await foreach (SnmpNotification notification in receiver.WithCancellation(within.Token)) return notification;
        throw new TimeoutException("no notification arrived");
    }

    [Fact]
    public async Task Trap_sends_a_notification_named_and_typed_by_the_MIB()
    {
        await using var receiver = new UdpSnmpNotificationReceiver(new IPEndPoint(IPAddress.Loopback, 0));
        Task<SnmpNotification> arrived = NextAsync(receiver);

        (int code, string output, string error) = await Cli.RunAsync("trap", $"127.0.0.1:{receiver.EndPoint.Port}", "linkDown", "ifIndex.2", "2", "ifAdminStatus.2", "down");

        Assert.True(code == 0, error);
        Assert.Empty(output);
        Assert.Contains($"trap linkDown sent to 127.0.0.1:{receiver.EndPoint.Port}", error, StringComparison.Ordinal);
        SnmpNotification notification = await arrived;
        Assert.Equal(PduType.TrapV2, notification.Kind);
        Assert.Equal(LinkDown, notification.TrapOid);
        Assert.Equal(
            [new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.1.2"), SnmpValue.Integer(2)), new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.7.2"), SnmpValue.Integer(2))],
            notification.Varbinds);
    }

    [Fact]
    public async Task An_inform_waits_for_the_managers_acknowledgement()
    {
        await using var receiver = new UdpSnmpNotificationReceiver(new IPEndPoint(IPAddress.Loopback, 0));
        Task<SnmpNotification> arrived = NextAsync(receiver);

        (int code, _, string error) = await Cli.RunAsync("trap", $"127.0.0.1:{receiver.EndPoint.Port}", "coldStart", "--inform");

        Assert.True(code == 0, error);
        Assert.Contains($"inform coldStart acknowledged by 127.0.0.1:{receiver.EndPoint.Port}", error, StringComparison.Ordinal);
        Assert.Equal(PduType.InformRequest, (await arrived).Kind);
    }

    [Fact]
    public async Task An_inform_nobody_acknowledges_exits_with_no_answer()
    {
        (int code, _, string error) = await Cli.RunAsync("trap", "127.0.0.1:9", "coldStart", "--inform", "--timeout", "200ms", "--retries", "0");

        Assert.Equal(CliExit.NoAnswer, code);
        Assert.Contains("did not acknowledge", error, StringComparison.Ordinal);
    }

    /// <summary>A manager's address without a port is UDP 162, where managers listen (RFC 3417 §3), not an agent's 161.</summary>
    [Fact]
    public async Task What_if_says_what_it_would_send_and_where_and_sends_nothing()
    {
        (int code, string output, string error) = await Cli.RunAsync("trap", "127.0.0.1", "coldStart", "--what-if");

        Assert.True(code == 0, error);
        Assert.Equal("what if: send trap coldStart to 127.0.0.1:162", output.Trim());
    }

    [Fact]
    public async Task The_uptime_is_the_one_given()
    {
        await using var receiver = new UdpSnmpNotificationReceiver(new IPEndPoint(IPAddress.Loopback, 0));
        Task<SnmpNotification> arrived = NextAsync(receiver);

        (int code, _, string error) = await Cli.RunAsync("trap", $"127.0.0.1:{receiver.EndPoint.Port}", "coldStart", "--uptime", "42s");

        Assert.True(code == 0, error);
        Assert.Equal(TimeSpan.FromSeconds(42), (await arrived).Uptime);
        Assert.Equal(ColdStart, (await arrived).TrapOid);
    }

    /// <summary>An uptime no duration holds is a usage error, and one TimeTicks cannot carry is refused rather than wrapped.</summary>
    [Theory]
    [InlineData("1e300", "--uptime takes a duration")]
    [InlineData("Infinity", "--uptime takes a duration")]
    [InlineData("99999999999d", "--uptime takes a duration")]
    [InlineData("500d", "--uptime is at most")]
    public async Task An_uptime_out_of_range_is_a_usage_error(string uptime, string said)
    {
        (int code, _, string error) = await Cli.RunAsync("trap", "127.0.0.1", "coldStart", "--uptime", uptime, "--what-if");

        Assert.Equal(CliExit.Usage, code);
        Assert.Contains(said, error, StringComparison.Ordinal);
    }

    /// <summary>A target the configuration names is sent to as a manager: on 162 unless its address names a port.</summary>
    [Fact]
    public async Task A_configured_name_is_a_manager_on_162_unless_its_address_says()
    {
        string path = Path.Combine(Directory.CreateTempSubdirectory("fathom-trap-").FullName, "fathom.yaml");
        await File.WriteAllTextAsync(path, """
            Fathom:
              Environments:
                ops:
                  Targets:
                    - { Name: nms-1, Address: 10.0.0.5 }
                    - { Name: nms-2, Address: "10.0.0.6:1162" }
            """);
        try
        {
            (int one, string first, string error) = await Cli.RunAsync("trap", "nms-1", "coldStart", "--config", path, "--what-if");
            Assert.True(one == 0, error);
            Assert.Equal("what if: send trap coldStart to 10.0.0.5:162", first.Trim());

            (int two, string second, error) = await Cli.RunAsync("trap", "nms-2", "coldStart", "--config", path, "--what-if");
            Assert.True(two == 0, error);
            Assert.Equal("what if: send trap coldStart to 10.0.0.6:1162", second.Trim());
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }

    [Fact]
    public async Task A_name_that_is_not_a_notification_is_refused()
    {
        (int code, _, string error) = await Cli.RunAsync("trap", "127.0.0.1:9", "sysName");

        Assert.Equal(CliExit.Usage, code);
        Assert.Contains("sysName is a Scalar, not a notification", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_value_the_MIB_cannot_hold_is_refused_before_anything_is_sent()
    {
        (int code, _, string error) = await Cli.RunAsync("trap", "127.0.0.1:9", "linkDown", "ifAdminStatus.2", "sideways");

        Assert.Equal(CliExit.Usage, code);
        Assert.Contains("'sideways' cannot be sent as ifAdminStatus.2", error, StringComparison.Ordinal);
    }

    /// <summary>RFC 1157 has no InformRequest: an inform at version 1 is refused before anything is sent.</summary>
    [Fact]
    public async Task An_inform_at_version_1_is_refused()
    {
        (int code, _, string error) = await Cli.RunAsync("trap", "127.0.0.1:9", "coldStart", "--inform", "--snmp-version", "1");

        Assert.Equal(CliExit.Usage, code);
        Assert.Contains("InformRequest", error, StringComparison.Ordinal);
    }
}
