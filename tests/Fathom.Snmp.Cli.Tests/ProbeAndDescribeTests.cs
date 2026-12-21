// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Xunit;

namespace Fathom.Cli.Tests;

/// <summary>
/// <b>The first two questions about a device, and the first about a name.</b> <c>probe</c> is
/// <c>Test-SnmpTarget</c> — is it up, and is it an agent; <c>describe</c> is <c>Get-SnmpMibNode</c> — what the
/// MIB says of an object.
/// </summary>
public sealed class ProbeAndDescribeTests : IAsyncLifetime
{
    private ISnmpListener _device = null!;

    public ValueTask InitializeAsync()
    {
        _device = SnmpVariableSet.From(
            [
                new Varbind(Oid.Parse("1.3.6.1.2.1.1.3.0"), SnmpValue.TimeTicks(6000)),
                new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1"u8.ToArray())),
            ], SnmpMib.Default).Serve();
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync() => _device.DisposeAsync();

    private string Address => $"127.0.0.1:{_device.EndPoint.Port}";

    /// <summary>An agent that answers: one aligned line under a header, with its round trip and what it calls itself.</summary>
    [Fact]
    public async Task Probe_says_a_target_answers_and_what_it_calls_itself()
    {
        (int code, string output, string error) = await Cli.RunAsync("probe", Address);

        Assert.True(code == 0, error);
        string[] lines = Cli.Lines(output);
        Assert.Equal(2, lines.Length);
        Assert.StartsWith("target", lines[0], StringComparison.Ordinal);
        Assert.Contains("answers", lines[0], StringComparison.Ordinal);
        Assert.Contains("sys_name", lines[0], StringComparison.Ordinal);
        Assert.StartsWith(Address, lines[1], StringComparison.Ordinal);
        Assert.Contains("core-1", lines[1], StringComparison.Ordinal);
        Assert.Contains("true", lines[1], StringComparison.Ordinal);
    }

    /// <summary>
    /// Several targets are each probed; one that does not answer is listed with why, the others still are, and
    /// the command exits with the partial code, so a script can tell part of the list is dark.
    /// </summary>
    [Fact]
    public async Task Probe_of_a_target_that_does_not_answer_lists_it_and_exits_partial()
    {
        (int code, string output, _) = await Cli.RunAsync("probe", Address, "127.0.0.1:9", "--timeout", "500ms", "--retries", "0");

        Assert.Equal(6, code);
        string[] lines = Cli.Lines(output);
        Assert.Equal(3, lines.Length);
        Assert.Contains("core-1", lines[1], StringComparison.Ordinal);
        Assert.StartsWith("127.0.0.1:9", lines[2], StringComparison.Ordinal);
        Assert.Contains("false", lines[2], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Probe_of_a_host_that_resolves_to_nothing_exits_two()
    {
        (int code, _, string error) = await Cli.RunAsync("probe", "no-such-host.invalid");

        Assert.Equal(2, code);
        Assert.Contains("no-such-host.invalid", error, StringComparison.Ordinal);
    }

    /// <summary><c>describe</c> prints what the MIB says, one fact a line: kind, syntax, access, enumeration, description.</summary>
    [Fact]
    public async Task Describe_prints_what_the_MIB_says_of_an_object()
    {
        (int code, string output, string error) = await Cli.RunAsync("describe", "ifOperStatus");

        Assert.True(code == 0, error);
        Assert.Contains("name:", output, StringComparison.Ordinal);
        Assert.Matches(@"oid:\s+1\.3\.6\.1\.2\.1\.2\.2\.1\.8", output);
        Assert.Matches(@"kind:\s+Column", output);
        Assert.Matches(@"access:\s+ReadOnly", output);
        Assert.Matches(@"enumeration:\s+up\(1\), down\(2\)", output);
        Assert.Matches(@"module:\s+IF-MIB", output);
    }

    /// <summary>An OID or an instance describes the object it names; a textual convention shows when the MIB has one.</summary>
    [Theory]
    [InlineData("1.3.6.1.2.1.1.5")]
    [InlineData("sysName.0")]
    public async Task Describe_takes_an_OID_or_an_instance_and_shows_the_syntax_s_convention(string asked)
    {
        (int code, string output, string error) = await Cli.RunAsync("describe", asked);

        Assert.True(code == 0, error);
        Assert.Matches(@"name:\s+sysName", output);
        Assert.Matches(@"syntax:\s+DisplayString", output);
        Assert.Matches(@"access:\s+ReadWrite", output);
        Assert.DoesNotContain("enumeration:", output, StringComparison.Ordinal);    // a fact the node lacks is left out
    }

    [Fact]
    public async Task Describe_of_a_name_nothing_defines_exits_two()
    {
        (int code, string output, string error) = await Cli.RunAsync("describe", "thereIsNoSuchObject");

        Assert.Equal(2, code);
        Assert.Equal("", output);
        Assert.Contains("thereIsNoSuchObject", error, StringComparison.Ordinal);
    }

    /// <summary><c>--mibs</c> loads a module first, so a name it defines describes and resolves.</summary>
    [Fact]
    public async Task Mibs_loads_a_module_before_the_command_resolves_names()
    {
        string folder = Directory.CreateTempSubdirectory("fathom-mibs-").FullName;
        try
        {
            string file = Path.Combine(folder, "ACME-MIB.txt");
            await File.WriteAllTextAsync(file, """
                ACME-MIB DEFINITIONS ::= BEGIN
                IMPORTS enterprises, OBJECT-TYPE, Integer32 FROM SNMPv2-SMI;
                acme OBJECT IDENTIFIER ::= { enterprises 99999 }
                acmeWidgets OBJECT-TYPE
                    SYNTAX      Integer32
                    UNITS       "widgets"
                    MAX-ACCESS  read-only
                    STATUS      current
                    DESCRIPTION "How many widgets."
                    ::= { acme 1 }
                END
                """, TestContext.Current.CancellationToken);

            (int code, string output, string error) = await Cli.RunAsync("describe", "acmeWidgets", "--mibs", file);
            Assert.True(code == 0, error);
            Assert.Matches(@"units:\s+widgets", output);
            Assert.Matches(@"description:\s+How many widgets\.", output);

            Assert.Equal("1.3.6.1.4.1.99999.1", (await Cli.RunAsync("resolve", "acmeWidgets", "--mibs", folder)).Out.Trim());
            Assert.Equal(2, (await Cli.RunAsync("resolve", "acmeWidgets")).Code);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>
    /// What <c>--mibs</c> import said is no longer thrown away (beta MIB-008): one line counting it, each diagnostic under
    /// --verbose, nothing under --quiet -- and the command still answers with what did import.
    /// </summary>
    [Fact]
    public async Task What_a_mibs_import_said_is_counted_and_said_under_verbose()
    {
        string folder = Directory.CreateTempSubdirectory("fathom-mibs-said-").FullName;
        try
        {
            string file = Path.Combine(folder, "ACME-HALF-MIB.txt");
            await File.WriteAllTextAsync(file, """
                ACME-HALF-MIB DEFINITIONS ::= BEGIN
                IMPORTS enterprises, OBJECT-TYPE, Integer32 FROM SNMPv2-SMI
                        vendorRoot FROM ACME-ROOT-MIB;
                acmeHalf OBJECT IDENTIFIER ::= { enterprises 99994 }
                acmeHalfKept OBJECT-TYPE
                    SYNTAX      Integer32
                    MAX-ACCESS  read-only
                    STATUS      current
                    DESCRIPTION "Imports."
                    ::= { acmeHalf 1 }
                acmeHalfLost OBJECT-TYPE
                    SYNTAX      Integer32
                    MAX-ACCESS  read-only
                    STATUS      current
                    DESCRIPTION "Hangs under a root nothing here defines."
                    ::= { vendorRoot 1 }
                END
                """, TestContext.Current.CancellationToken);

            (int code, _, string error) = await Cli.RunAsync("resolve", "acmeHalfKept", "--mibs", file);
            (_, _, string verbose) = await Cli.RunAsync("resolve", "acmeHalfKept", "--mibs", file, "--verbose");
            (_, _, string quiet) = await Cli.RunAsync("resolve", "acmeHalfKept", "--mibs", file, "--quiet");

            Assert.True(code == 0, error);
            Assert.Contains("0 error(s), 1 warning(s)", error, StringComparison.Ordinal);
            Assert.Contains("anchor 'vendorRoot' is not defined", verbose, StringComparison.Ordinal);
            Assert.DoesNotContain("warning", quiet, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task Mibs_that_do_not_exist_is_a_usage_error()
    {
        (int code, _, string error) = await Cli.RunAsync("resolve", "sysName", "--mibs", "/no/such/mibs/ACME-MIB.txt");

        Assert.Equal(2, code);
        Assert.Contains("ACME-MIB", error, StringComparison.Ordinal);
    }
}
