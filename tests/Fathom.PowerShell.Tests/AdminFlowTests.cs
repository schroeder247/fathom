// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using Fathom.Snmp;
using Xunit;

namespace Fathom.PowerShell.Tests;

/// <summary>
/// <b>The module as an operator drives it.</b> Each case is a line an administrator types — a spreadsheet of
/// hosts piped into a read, a table filtered by a column and exported, a list with a dark host in it, a YAML
/// plan opened by path — run in a hosted runspace against a served agent on loopback.
/// </summary>
public sealed class AdminFlowTests : IAsyncLifetime
{
    private ISnmpListener _device = null!;
    private Runspace _runspace = null!;
    private string _yaml = string.Empty;

    public ValueTask InitializeAsync()
    {
        _device = SnmpVariableSet.From(
        [
            new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1"u8.ToArray())),
            new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.1.1"), SnmpValue.Integer(1)),
            new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.1.2"), SnmpValue.Integer(2)),
            new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.2.1"), SnmpValue.OctetString("eth0"u8.ToArray())),
            new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.2.2"), SnmpValue.OctetString("eth1"u8.ToArray())),
            new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.8.1"), SnmpValue.Integer(1)),         // ifOperStatus up(1)
            new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.8.2"), SnmpValue.Integer(2)),         // down(2)
            new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.10.1"), SnmpValue.Counter32(500)),
            new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.10.2"), SnmpValue.Counter32(70)),
        ], SnmpMib.Default).Serve();

        InitialSessionState state = InitialSessionState.CreateDefault();
        state.ImportPSModule(typeof(GetSnmpValueCommand).Assembly.Location);
        _runspace = RunspaceFactory.CreateRunspace(state);
        _runspace.Open();
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        _runspace.Dispose();
        await _device.DisposeAsync();
        if (_yaml.Length > 0) File.Delete(_yaml);
    }

    private string Address => $"127.0.0.1:{_device.EndPoint.Port}";

    private (Collection<PSObject> Output, IReadOnlyList<ErrorRecord> Errors) Invoke(string script)
    {
        using var shell = System.Management.Automation.PowerShell.Create();
        shell.Runspace = _runspace;
        shell.AddScript(script);
        Collection<PSObject> output = shell.Invoke();
        return (output, [.. shell.Streams.Error]);
    }

    private Collection<PSObject> Run(string script)
    {
        (Collection<PSObject> output, IReadOnlyList<ErrorRecord> errors) = Invoke(script);
        Assert.True(errors.Count == 0, string.Join("; ", errors.Select(e => e.ToString())));
        return output;
    }

    private static object? Property(PSObject item, string name) => item.Properties[name]?.Value;

    [Fact]
    public void A_spreadsheet_of_hosts_pipes_into_a_read_and_each_answer_says_whose_it_is()
    {
        Collection<PSObject> read = Run($"""
            @'
            Name,Address
            edge-1,{Address}
            edge-2,{Address}
            '@ | ConvertFrom-Csv | Get-SnmpValue -Object sysName.0
            """);

        Assert.Equal(2, read.Count);
        Assert.Equal(["edge-1", "edge-2"], read.Select(item => (string)Property(item, "Target")!).Order());
        Assert.All(read, item => Assert.Equal("core-1", Property(item, "Value")!.ToString()));
    }

    [Fact]
    public void A_row_without_a_device_column_is_an_error_that_names_the_columns_it_takes()
    {
        (_, IReadOnlyList<ErrorRecord> errors) = Invoke("[pscustomobject]@{ Site = 'hq' } | Get-SnmpValue -Object sysName.0");

        ErrorRecord error = Assert.Single(errors);
        Assert.Contains("ComputerName", error.Exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_table_row_is_an_object_with_a_property_per_column()
    {
        Collection<PSObject> up = Run($"Get-SnmpTable {Address} ifTable | Where-Object ifOperStatus -eq up");

        PSObject row = Assert.Single(up);
        Assert.Equal("eth0", Property(row, "ifDescr"));
        Assert.Equal(new Counter32(500), Property(row, "ifInOctets"));                   // the column's own type, so Sort-Object sorts it
        Assert.Equal(Address, Property(row, "Target"));
        Assert.Equal(1, Property(row, "ifIndex"));                                       // the INDEX, typed
    }

    [Fact]
    public void A_table_exports_to_csv_with_its_columns_as_headers()
    {
        Collection<PSObject> csv = Run($"Get-SnmpTable {Address} ifTable | Sort-Object ifInOctets | ConvertTo-Csv -NoTypeInformation");

        string header = csv[0].BaseObject.ToString()!;
        Assert.Contains("\"IfDescr\"", header, StringComparison.Ordinal);
        Assert.Contains("\"IfOperStatus\"", header, StringComparison.Ordinal);
        Assert.Contains("\"Target\"", header, StringComparison.Ordinal);
        Assert.Contains("\"eth1\"", csv[1].BaseObject.ToString()!, StringComparison.Ordinal);   // 70 sorts before 500
    }

    [Fact]
    public void A_dark_host_in_a_list_is_one_error_and_the_rest_still_answer_side_by_side()
    {
        var clock = Stopwatch.StartNew();
        (Collection<PSObject> output, IReadOnlyList<ErrorRecord> errors) = Invoke(
            $"'127.0.0.1:1', '127.0.0.2:1', '{Address}' | Get-SnmpValue -Object sysName.0 -Timeout 2");
        clock.Stop();

        PSObject answer = Assert.Single(output);
        Assert.Equal(Address, Property(answer, "Target"));
        Assert.Equal(2, errors.Count);
        Assert.All(errors, error => Assert.Equal(ErrorCategory.ConnectionError, error.CategoryInfo.Category));
        Assert.Equal(["127.0.0.1:1", "127.0.0.2:1"], errors.Select(error => error.TargetObject?.ToString()).Order());
        // Side by side, the two dark hosts cost one timeout's worth of retries, not two.
        // Each dark host costs three 2s attempts (two retries); one after another that is 12s, side by side 6s.
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(9), $"took {clock.Elapsed}: the reads ran one after another");
    }

    [Fact]
    public void A_v3_user_the_context_does_not_declare_is_refused_by_name()
    {
        (_, IReadOnlyList<ErrorRecord> errors) = Invoke($"Get-SnmpValue {Address} sysName.0 -User nobody");

        ErrorRecord error = Assert.Single(errors);
        Assert.Contains("'nobody' is not a user the context declares", error.Exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_yaml_plan_opens_by_path()
    {
        _yaml = Path.Combine(Path.GetTempPath(), $"fathom-{Guid.NewGuid():N}.yaml");
        File.WriteAllText(_yaml, $"""
            Fathom:
              Environments:
                lab:
                  Scopes:
                    dc-a:
                      Targets:
                        - Name: core-1
                          Address: {Address}
                          Community: public
            """);

        Collection<PSObject> read = Run($"Set-FathomContext -Path '{_yaml}'; Get-SnmpValue core-1 sysName.0");

        Assert.Equal("core-1", Property(Assert.Single(read), "Value")!.ToString());
    }
}
