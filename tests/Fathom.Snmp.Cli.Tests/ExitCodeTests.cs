// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom.Snmp;
using Microsoft.Extensions.Logging.Testing;
using Xunit;

namespace Fathom.Cli.Tests;

/// <summary>
/// <b>The exit code says what happened.</b> A script tells a target that is down from a passphrase that is wrong
/// from an agent that said no from a scope with a dark corner, by the code alone: each is its own, they are listed
/// by <c>fathom --help</c>, and a failure nobody designed for is none of them.
/// </summary>
public sealed class ExitCodeTests : IAsyncLifetime
{
    private static readonly Dictionary<string, string> Passphrases = new()
    {
        ["FATHOM_AUTH_PASSPHRASE"] = "auth-pass-1234",
        ["FATHOM_PRIV_PASSPHRASE"] = "priv-pass-1234",
    };

    private ISnmpListener _community = null!;
    private UdpSnmpListener _v3 = null!;

    // What the in-process agents heard, with when: on Windows CI under a full run this fixture's agent once missed a
    // probe's single 300 ms datagram, and the Windows pass traced the fault to agents in a starved test host. A 1604
    // after the probe gave up says starved; none at all says the datagram never reached the agent.
    private readonly FakeLogCollector _heard = new();

    private string Heard() => string.Join("\n  ", _heard.GetSnapshot().Select(record => $"{record.Timestamp:HH:mm:ss.fff} {record.Category} [{record.Id.Id}] {record.Message}"));

    public ValueTask InitializeAsync()
    {
        SnmpVariableSet served = SnmpVariableSet.From([new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1"u8.ToArray()))], SnmpMib.Default);
        _community = served.Serve(community: "public", writeCommunity: "private", logger: new FakeLogger(_heard, "community"));
        _v3 = new UdpSnmpListener(
            new SnmpAgent(served), new IPEndPoint(IPAddress.Loopback, 0), new BerSnmpCodec(), logger: new FakeLogger(_heard, "v3"),
            usm: new UsmEngine([0x80, 0x00, 0x1f, 0x88, 0x80, 0x0c, 0x0a, 0x0f, 0x0e],
                [UsmUsers.Define("ops", u => u.WithAuth(AuthProtocol.HmacSha256, "auth-pass-1234").WithPriv(PrivProtocol.Aes128, "priv-pass-1234"))]));
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await _community.DisposeAsync();
        await _v3.DisposeAsync();
    }

    private string Community => $"127.0.0.1:{_community.EndPoint.Port}";

    private string V3 => $"127.0.0.1:{_v3.EndPoint.Port}";

    [Fact]
    public async Task Done_is_zero()
    {
        (int code, _, _) = await Cli.RunAsync("get", Community, "sysName.0");

        Assert.Equal(0, code);
    }

    [Fact]
    public async Task A_target_that_does_not_answer_is_three()
    {
        (int code, _, _) = await Cli.RunAsync("get", "127.0.0.1:9", "sysName.0", "--timeout", "300ms", "--retries", "0");

        Assert.Equal(3, code);
    }

    /// <summary>The engine refuses a user it does not know, and a digest made with the wrong passphrase: neither is a target that is down.</summary>
    [Theory]
    [InlineData("nobody", "auth-pass-1234")]
    [InlineData("ops", "not-the-passphrase")]
    public async Task Credentials_the_agent_rejects_are_four(string user, string passphrase)
    {
        var environment = new Dictionary<string, string>(Passphrases) { ["FATHOM_AUTH_PASSPHRASE"] = passphrase };

        (int code, string output, string error) = await Cli.RunAsync(CliTerminal.None, environment,
            "get", V3, "sysName.0", "--user", user, "--auth-protocol", "SHA-256", "--priv-protocol", "AES", "--timeout", "2s", "--retries", "0");

        Assert.Equal(4, code);
        Assert.Equal("", output);
        Assert.StartsWith("fathom: ", error, StringComparison.Ordinal);
    }

    /// <summary>A write the principal may not make is refused by the agent's access control: four, as a credential is.</summary>
    [Fact]
    public async Task A_write_the_principal_may_not_make_is_four()
    {
        (int code, _, string error) = await Cli.RunAsync("set", Community, "sysName.0", "core-9", "--yes");            // public reads only

        Assert.Equal(4, code);
        Assert.Contains("authorizationError", error, StringComparison.Ordinal);
    }

    /// <summary>An SNMPv1 agent answers an object it does not hold with error-status noSuchName: the agent's answer, and an error.</summary>
    [Fact]
    public async Task An_error_status_from_the_agent_is_five()
    {
        (int code, _, string error) = await Cli.RunAsync("get", Community, "sysLocation.0", "--snmp-version", "1");

        Assert.Equal(5, code);
        Assert.Contains("noSuchName", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Some_targets_answering_and_some_not_is_six_and_none_answering_is_three()
    {
        DateTimeOffset asked = TimeProvider.System.GetLocalNow();
        (int some, _, string someError) = await Cli.RunAsync("probe", Community, "127.0.0.1:9", "--timeout", "300ms", "--retries", "0");
        (int none, _, _) = await Cli.RunAsync("probe", "127.0.0.1:9", "127.0.0.1:10", "--timeout", "300ms", "--retries", "0");

        Assert.True(some == 6, $"probe exited {some}, asked from {asked:HH:mm:ss.fff}: {someError}\nthe agent at {Community} logged:\n  {Heard()}");
        Assert.Equal(3, none);
    }

    /// <summary>
    /// A failure nobody designed for is reported as what it is -- an error inside fathom, with its stack, under its
    /// own code -- never dressed as the target's fault or the caller's, and never as a crash of the process.
    /// </summary>
    [Fact]
    public async Task A_failure_nobody_designed_for_is_reported_as_an_internal_error_with_its_own_code()
    {
        var faulty = new CliTerminal(() => throw new InvalidCastException("the terminal broke"), null);

        (int code, string output, string error) = await Cli.RunAsync(faulty, new Dictionary<string, string>(), "set", Community, "sysName.0", "core-9", "--community", "private");

        Assert.Equal(7, code);
        Assert.Equal("", output);
        Assert.Contains("fathom: internal error: InvalidCastException: the terminal broke", error, StringComparison.Ordinal);
        Assert.Contains("   at ", error, StringComparison.Ordinal);                                 // the stack: a bug is reported with what finds it
        Assert.Contains("this is a bug in fathom", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_root_help_lists_every_code()
    {
        (int code, string output, _) = await Cli.RunAsync("--help");

        Assert.Equal(0, code);
        string[] listed = [.. Cli.Lines(output).SkipWhile(line => line != "Exit codes:").Skip(1).TakeWhile(line => char.IsDigit(line[0])).Select(line => line.Split(' ')[0])];
        Assert.Equal(["0", "1", "2", "3", "4", "5", "6", "7", "130"], listed);
        Assert.Contains("143", output, StringComparison.Ordinal);
    }
}
