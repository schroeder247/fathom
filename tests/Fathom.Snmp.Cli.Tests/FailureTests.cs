// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Net.Sockets;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Cli.Tests;

/// <summary>
/// <b>A failure an operator can cause is one line that says what to try.</b> A port that is taken, a target the
/// configuration does not name, a path that cannot be written, a cache this account may not touch: each leaves as
/// <c>fathom: …</c> on stderr and a documented exit code -- never as a stack, and never after work that was bound to
/// be thrown away.
/// </summary>
public sealed class FailureTests
{
    private static SnmpVariableSet Recorded() => SnmpVariableSet.From(
        [
            new Varbind(Oid.Parse("1.3.6.1.2.1.1.1.0"), SnmpValue.OctetString("Acme edge switch"u8.ToArray())),
            new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("edge-1"u8.ToArray())),
        ], SnmpMib.Default);

    private static string Recording()
    {
        string path = Path.Combine(Directory.CreateTempSubdirectory("fathom-cli-failure-").FullName, "edge-1.snmprec");
        Recorded().SaveSnmprec(path);
        return path;
    }

    [Fact]
    public async Task Serve_on_a_port_another_program_holds_is_one_line_naming_the_option()
    {
        using var holder = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        string taken = $"127.0.0.1:{((IPEndPoint)holder.Client.LocalEndPoint!).Port}";

        (int code, string output, string error) = await Cli.RunAsync("serve", Recording(), "--listen", taken);

        Assert.Equal(1, code);
        Assert.Equal("", output);
        string line = Assert.Single(Cli.Lines(error));
        Assert.StartsWith($"fathom: cannot answer at {taken}: ", line, StringComparison.Ordinal);
        Assert.Contains("--listen", line, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Config_show_of_a_target_the_configuration_does_not_name_is_a_usage_error_naming_those_it_does()
    {
        string configuration = Path.Combine(Directory.CreateTempSubdirectory("fathom-cli-failure-").FullName, "fathom.yaml");
        await File.WriteAllTextAsync(configuration, """
            Fathom:
              Environments:
                lab:
                  Targets: [ { Name: core-1, Address: "127.0.0.1:1161" } ]
            """, TestContext.Current.CancellationToken);

        (int code, string output, string error) = await Cli.RunAsync("config", "show", "--target", "core-9", "--config", configuration);

        Assert.Equal(2, code);
        Assert.Equal("", output);
        string line = Assert.Single(Cli.Lines(error));
        Assert.StartsWith("fathom: ", line, StringComparison.Ordinal);
        Assert.Contains("'core-9'", line, StringComparison.Ordinal);
        Assert.Contains("core-1", line, StringComparison.Ordinal);
    }

    /// <summary>A walk of a whole device takes minutes; a path that cannot be written is known before the first request.</summary>
    [Fact]
    public async Task Snapshot_to_a_folder_that_is_not_there_fails_before_anything_is_asked_of_the_target()
    {
        var agent = new Counting(new SnmpAgent(Recorded()));
        await using ISnmpListener device = agent.Serve();
        string nowhere = Path.Combine(Directory.CreateTempSubdirectory("fathom-cli-failure-").FullName, "no-such-folder", "edge-1.snmprec");

        (int code, string output, string error) = await Cli.RunAsync("snapshot", device.EndPoint.ToString(), "--out", nowhere);

        Assert.Equal(2, code);
        Assert.Equal("", output);
        Assert.Contains("--out", Assert.Single(Cli.Lines(error)), StringComparison.Ordinal);
        Assert.Equal(0, agent.Requests);
    }

    [Fact]
    public async Task Snapshot_to_a_folder_this_account_may_not_write_fails_before_anything_is_asked_and_says_to_elevate()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess, "a folder's mode refuses nobody here");
        var agent = new Counting(new SnmpAgent(Recorded()));
        await using ISnmpListener device = agent.Serve();
        string folder = Directory.CreateTempSubdirectory("fathom-cli-failure-").FullName;
        UnixMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);

        try
        {
            (int code, _, string error) = await Cli.RunAsync("snapshot", device.EndPoint.ToString(), "--out", Path.Combine(folder, "edge-1.snmprec"));

            Assert.Equal(1, code);
            Assert.Contains("run elevated", Assert.Single(Cli.Lines(error)), StringComparison.Ordinal);
            Assert.Equal(0, agent.Requests);
        }
        finally
        {
            UnixMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    /// <summary>A recording that was there stays as it was when the walk that would replace it fails.</summary>
    [Fact]
    public async Task A_snapshot_that_fails_leaves_the_recording_it_would_have_replaced()
    {
        string recording = Recording();
        string before = await File.ReadAllTextAsync(recording, TestContext.Current.CancellationToken);

        (int code, _, _) = await Cli.RunAsync("snapshot", "127.0.0.1:9", "--out", recording, "--timeout", "300ms", "--retries", "0");

        Assert.Equal(3, code);
        Assert.Equal(before, await File.ReadAllTextAsync(recording, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Removing_a_module_from_a_cache_this_account_may_not_write_is_one_line_that_says_to_elevate()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess, "a folder's mode refuses nobody here");
        string folder = Directory.CreateTempSubdirectory("fathom-cli-failure-").FullName;
        string mib = Path.Combine(folder, "ACME-GUARDED-MIB.mib");
        await File.WriteAllTextAsync(mib, """
            ACME-GUARDED-MIB DEFINITIONS ::= BEGIN
            IMPORTS MODULE-IDENTITY, OBJECT-TYPE, Integer32, enterprises FROM SNMPv2-SMI;
            acmeGuardedMIB MODULE-IDENTITY
                LAST-UPDATED "202601010000Z" ORGANIZATION "Acme Networks" CONTACT-INFO "noc@example.invalid" DESCRIPTION "Guarded objects."
                ::= { enterprises 64001 }
            acmeGuardedLevel OBJECT-TYPE
                SYNTAX Integer32 MAX-ACCESS read-only STATUS current DESCRIPTION "A level."
                ::= { acmeGuardedMIB 1 }
            END
            """, TestContext.Current.CancellationToken);
        (int imported, string where, string said) = await Cli.RunAsync("mib", "import", mib, "--scope", "all-users");
        Assert.True(imported == 0, said);
        string entry = Path.GetDirectoryName(where.Trim().Split('\t')[2])!;
        UnixMode(entry, UnixFileMode.UserRead | UnixFileMode.UserExecute);

        try
        {
            (int code, string output, string error) = await Cli.RunAsync("mib", "remove", "ACME-GUARDED-MIB", "--scope", "all-users", "--yes");

            Assert.Equal(1, code);
            Assert.Equal("", output);
            string line = Assert.Single(Cli.Lines(error));
            Assert.StartsWith("fathom: ACME-GUARDED-MIB is in the all-users cache", line, StringComparison.Ordinal);
            Assert.Contains("run elevated", line, StringComparison.Ordinal);
        }
        finally
        {
            UnixMode(entry, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    // A folder's mode, on the systems that have one; every test that calls this has skipped itself on Windows first.
    private static void UnixMode(string path, UnixFileMode mode)
    {
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, mode);
    }
}
