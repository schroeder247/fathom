// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections;
using System.Collections.ObjectModel;
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using System.Text.Json.Nodes;
using Fathom.Snmp;
using Xunit;

namespace Fathom.PowerShell.Tests;

/// <summary>
/// <b>The cmdlets, in a real runspace.</b> Invoked the way the shell invokes them — parameter binding, the
/// pipeline, error records — against a device this test serves, so the assertions are about the surface an
/// operator meets rather than about method calls.
/// </summary>
public sealed class CmdletTests : IAsyncLifetime
{
    private ISnmpListener _device = null!;
    private ISnmpListener _wide = null!;
    private Counting _counting = null!;
    private Runspace _runspace = null!;

    /// <summary>An agent that remembers how many requests it was asked, so "did the walk stop?" is a number.</summary>
    private sealed class Counting(ISnmpAgent inner) : ISnmpAgent
    {
        private int _asked;

        public int Asked => Volatile.Read(ref _asked);

        public ValueTask<SnmpMessage?> HandleAsync(SnmpMessage request, SnmpRequestContext context, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _asked);
            return inner.HandleAsync(request, context, cancellationToken);
        }
    }

    public ValueTask InitializeAsync()
    {
        _device = SnmpVariableSet.From(
        [
            new Varbind(Oid.Parse("1.3.6.1.2.1.1.1.0"), SnmpValue.OctetString("a served switch"u8.ToArray())),
            new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1"u8.ToArray())),
            new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.1.1"), SnmpValue.Integer(1)),
            new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.2.1"), SnmpValue.OctetString("eth0"u8.ToArray())),
            new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.6.1"), SnmpValue.OctetString([0x00, 0x1A, 0x2B, 0x3C, 0x4D, 0x5E])),
            new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.7.1"), SnmpValue.Integer(2)),
            new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.10.1"), SnmpValue.Counter32(500)),
            new Varbind(Oid.Parse("1.3.6.1.2.1.25.1.2.0"), SnmpValue.OctetString([0x07, 0xEA, 0x09, 0x0E, 0x0D, 0x1E, 0x00, 0x00, (byte)'+', 0x02, 0x00])),
            new Varbind(Oid.Parse("1.3.6.1.2.1.25.2.3.1.1.1"), SnmpValue.Integer(1)),
            new Varbind(Oid.Parse("1.3.6.1.2.1.25.2.3.1.2.1"), SnmpValue.ObjectIdentifier(Oid.Parse("1.3.6.1.2.1.25.2.1.2"))),
        ], SnmpMib.Default).Serve(writeCommunity: "public");   // Set-SnmpValue writes here, so the rig grants it

        // Sixty rows, so "the whole table" and "one row" are far apart.
        var wide = new List<Varbind>();
        for (int i = 1; i <= 60; i++)
            wide.Add(new Varbind(Oid.Parse($"1.3.6.1.2.1.2.2.1.2.{i}"), SnmpValue.OctetString(System.Text.Encoding.ASCII.GetBytes($"eth{i}"))));
        wide.Add(new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.3.1"), SnmpValue.Integer(6)));       // the next column: where a walk ends
        _counting = new Counting(new SnmpAgent(SnmpVariableSet.From(wide, SnmpMib.Default)));
        _wide = _counting.Serve();

        InitialSessionState state = InitialSessionState.CreateDefault();
        state.ImportPSModule(Path.Combine(Path.GetDirectoryName(typeof(GetSnmpValueCommand).Assembly.Location)!, "Fathom.Snmp.psd1"));   // as Import-Module loads it: the manifest, with its types and format files

        _runspace = RunspaceFactory.CreateRunspace(state);
        _runspace.Open();

        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        _runspace.Dispose();
        await _wide.DisposeAsync();
        await _device.DisposeAsync();
    }

    private string Address => $"127.0.0.1:{_device.EndPoint.Port}";

    private string WideAddress => $"127.0.0.1:{_wide.EndPoint.Port}";

    /// <summary>The configuration every context test starts from: one scope, one target, one watch.</summary>
    private string Configuration => $$"""
        @{
            Environments = @{
                lab = @{
                    Interval = '00:00:05'
                    Scopes = @{
                        'dc-a' = @{
                            Targets = @(
                                @{ Name = 'core-1'; Address = '{{Address}}'; Community = 'public' }
                            )
                        }
                    }
                }
            }
            Watches = @{ system = @{ Objects = @('sysName.0'); Interval = '00:00:05' } }
        }
        """;

    private Collection<PSObject> Run(string script)
    {
        using var shell = System.Management.Automation.PowerShell.Create();
        shell.Runspace = _runspace;
        shell.AddScript(script);

        Collection<PSObject> results = shell.Invoke();
        Assert.False(shell.HadErrors, string.Join("; ", shell.Streams.Error.Select(e => e.ToString())));
        return results;
    }

    /// <summary>A script's output and the progress records it wrote — the stream the documentation harness ignores.</summary>
    private IReadOnlyList<ProgressRecord> Progress(string script)
    {
        using var shell = System.Management.Automation.PowerShell.Create();
        shell.Runspace = _runspace;
        shell.AddScript(script);
        shell.Invoke();
        Assert.False(shell.HadErrors, string.Join("; ", shell.Streams.Error.Select(e => e.ToString())));
        return [.. shell.Streams.Progress];
    }

    // ── progress, written on the pipeline thread and completed ──────────────────────────────────────

    [Fact]
    public void Invoke_SnmpWalk_reports_its_progress_and_completes_it()
    {
        IReadOnlyList<ProgressRecord> progress = Progress($"Invoke-SnmpWalk {WideAddress} ifDescr");

        Assert.Contains(progress, record => record.Activity.StartsWith("Walking ifDescr", StringComparison.Ordinal) && record.RecordType == ProgressRecordType.Processing);
        Assert.Equal(ProgressRecordType.Completed, progress[^1].RecordType);
        Assert.Equal("60 read", progress[^1].StatusDescription);
    }

    [Fact]
    public void Get_SnmpTable_reports_the_cells_it_walks_and_completes()
    {
        IReadOnlyList<ProgressRecord> progress = Progress($"Get-SnmpTable {WideAddress} ifTable");

        Assert.Contains(progress, record => record.StatusDescription.Contains("cells, in column ifDescr", StringComparison.Ordinal));
        Assert.Contains(progress, record => record.StatusDescription.Contains("61 cells read", StringComparison.Ordinal));
        Assert.Equal(ProgressRecordType.Completed, progress[^1].RecordType);
    }

    [Fact]
    public void A_fan_out_reports_n_of_m_targets_with_each_target_a_child()
    {
        IReadOnlyList<ProgressRecord> progress = Progress($"'{Address}', '{WideAddress}' | Get-SnmpTable -Table ifTable");

        Assert.Contains(progress, record => record.ActivityId == 1 && record.StatusDescription.EndsWith("of 2 done", StringComparison.Ordinal));
        Assert.Contains(progress, record => record.ActivityId > 1 && record.ParentActivityId == 1 && record.StatusDescription.Contains("cells", StringComparison.Ordinal));
        Assert.Contains(progress, record => record.ActivityId > 1 && record.RecordType == ProgressRecordType.Completed);
        Assert.Equal(ProgressRecordType.Completed, progress[^1].RecordType);
        Assert.Equal(1, progress[^1].ActivityId);
    }

    [Fact]
    public void Get_SnmpModule_reports_its_get_and_walks_as_steps()
    {
        IReadOnlyList<ProgressRecord> progress = Progress($"Get-SnmpModule -Target {Address} -Module IF-MIB");

        Assert.Contains(progress, record => record.Activity.StartsWith("Reading IF-MIB", StringComparison.Ordinal) && record.StatusDescription.Contains("at ifTable", StringComparison.Ordinal) && record.PercentComplete >= 0);
        Assert.Equal(ProgressRecordType.Completed, progress[^1].RecordType);
    }

    private static string Text(PSObject item, string property) => item.Properties[property].Value?.ToString() ?? "";

    [Fact]
    public void Get_SnmpValue_reads_by_mib_name()
    {
        Collection<PSObject> read = Run($"Get-SnmpValue {Address} sysDescr.0, sysName.0");

        Assert.Equal(2, read.Count);
        Assert.Contains(read, item => Text(item, "Value").Contains("a served switch", StringComparison.Ordinal));
    }

    /// <summary><c>snmpgetnext</c>: one GETNEXT, each object's successor.</summary>
    [Fact]
    public void Get_SnmpValue_Next_reads_each_object_s_successor()
    {
        Collection<PSObject> read = Run($"Get-SnmpValue {Address} sysDescr.0, ifIndex -Next");

        Assert.Equal(["sysName.0", "ifIndex.1"], read.Select(item => Text(item, "Object")));
    }

    /// <summary><c>snmpbulkget -Cn1 -Cr2</c>: one GETBULK, the non-repeater once, the rest row by row.</summary>
    [Fact]
    public void Get_SnmpValue_MaxRepetitions_reads_one_GETBULK()
    {
        Collection<PSObject> read = Run($"Get-SnmpValue {Address} sysDescr, ifIndex, ifDescr -NonRepeaters 1 -MaxRepetitions 2");

        Assert.Equal(["sysDescr.0", "ifIndex.1", "ifDescr.1", "ifDescr.1", "ifPhysAddress.1"], read.Select(item => Text(item, "Object")));
    }

    [Fact]
    public void Get_SnmpValue_refuses_Next_together_with_a_bulk_count()
    {
        using var shell = System.Management.Automation.PowerShell.Create();
        shell.Runspace = _runspace;
        shell.AddScript($"Get-SnmpValue {Address} sysDescr -Next -MaxRepetitions 2");

        string error;
        try
        {
            shell.Invoke();
            error = string.Join("; ", shell.Streams.Error.Select(e => e.ToString()));
        }
        catch (RuntimeException thrown)
        {
            error = thrown.Message;
        }

        Assert.Contains("-Next", error, StringComparison.Ordinal);
    }

    /// <summary><c>snmpwalk host sysName.0</c> prints sysName.0, and so does a walk from the shell.</summary>
    [Fact]
    public void Invoke_SnmpWalk_of_an_instance_answers_the_instance()
    {
        Collection<PSObject> walked = Run($"Invoke-SnmpWalk {Address} sysName.0");

        Assert.Equal("core-1", Text(Assert.Single(walked), "Value"));
    }

    [Theory]
    [InlineData("Set-SnmpIdentify -Hops 0")]
    [InlineData("Set-SnmpIdentify -Hops 17")]
    [InlineData("Find-SnmpDevice -Hops 0")]
    [InlineData("Find-SnmpDevice -Hops 17")]
    public void Hops_outside_1_to_16_is_refused_at_binding(string script)
    {
        using var shell = System.Management.Automation.PowerShell.Create();
        shell.Runspace = _runspace;
        shell.AddScript(script);
        string error;
        try
        {
            shell.Invoke();
            error = string.Join("; ", shell.Streams.Error.Select(e => e.ToString()));
        }
        catch (RuntimeException thrown)
        {
            error = thrown.Message;
        }

        Assert.Contains("Cannot validate argument on parameter 'Hops'", error, StringComparison.Ordinal);
    }

    /// <summary>A file with no <c>Fathom:</c> root is not an empty configuration: it is refused, naming the file.</summary>
    [Theory]
    [InlineData(".yaml", "Environments:\n  lab: {}\n")]
    [InlineData(".json", "{ \"Environments\": {} }")]
    public void A_configuration_file_with_no_Fathom_root_is_refused_naming_the_file(string extension, string text)
    {
        string path = Path.Combine(Path.GetTempPath(), $"fathom-noroot-{Guid.NewGuid():N}{extension}");
        File.WriteAllText(path, text);
        try
        {
            using var shell = System.Management.Automation.PowerShell.Create();
            shell.Runspace = _runspace;
            shell.AddScript($"Import-FathomConfiguration -Path '{path}'");
            string error;
            try
            {
                shell.Invoke();
                error = string.Join("; ", shell.Streams.Error.Select(e => e.ToString()));
            }
            catch (RuntimeException thrown)
            {
                error = thrown.Message;
            }

            Assert.Contains(Path.GetFileName(path), error, StringComparison.Ordinal);
            Assert.Contains("Fathom:", error, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>A device's Prometheus module is named for what it is (its sysName), never for the address it was read at.</summary>
    [Fact]
    public void Export_SnmpTemplate_names_a_prometheus_module_for_the_device_not_its_address()
    {
        string module = (string)Run($"Export-SnmpTemplate {Address} -Format prometheus -Subtree system").Single().BaseObject;

        Assert.Contains("  core-1:", module, StringComparison.Ordinal);
        Assert.DoesNotContain(Address, module, StringComparison.Ordinal);
    }

    [Fact]
    public void Test_SnmpTarget_says_whether_the_agent_answers()
    {
        Collection<PSObject> probed = Run($"Test-SnmpTarget {Address}");

        PSObject probe = Assert.Single(probed);
        Assert.True(Text(probe, "Answers") == "True", $"the probe says the agent did not answer: {Text(probe, "Error")}");   // the probe's own reason, when it fails
        Assert.Equal("core-1", Text(probe, "SysName"));
        Assert.Equal("", Text(probe, "Error"));
    }

    [Fact]
    public void Invoke_SnmpWalk_streams_a_subtree()
    {
        Collection<PSObject> walked = Run($"Invoke-SnmpWalk {Address} system");

        Assert.Equal(2, walked.Count);
    }

    /// <summary>
    /// A compiled table comes back as its compiled records — the SDK's own <c>IfMib.IfEntry</c>, typed properties
    /// and enums — stamped with the device, so Format-Table and Where-Object work on it without ceremony.
    /// </summary>
    [Fact]
    public void Get_SnmpTable_of_a_compiled_table_returns_its_records()
    {
        PSObject row = Assert.Single(Run($"Get-SnmpTable {Address} ifTable"));

        Fathom.Mibs.IfMib.IfEntry entry = Assert.IsType<Fathom.Mibs.IfMib.IfEntry>(row.BaseObject);
        Assert.Equal(Fathom.Mibs.IfMib.IfAdminStatusValue.Down, entry.IfAdminStatus);
        Assert.Equal("eth0", entry.IfDescr);
        Assert.Equal(Address, Text(row, "Target"));
    }

    /// <summary><c>-AsDictionary</c>: the one keyed collection C#'s TableAsync answers, indexed by the typed INDEX.</summary>
    [Fact]
    public void Get_SnmpTable_AsDictionary_is_the_rows_by_their_typed_index()
    {
        Collection<PSObject> read = Run($"$t = Get-SnmpTable {Address} ifTable -AsDictionary; ,$t; $t[1].IfDescr");

        Assert.IsAssignableFrom<IReadOnlyDictionary<int, Fathom.Mibs.IfMib.IfEntry>>(read[0].BaseObject);
        Assert.Equal("eth0", read[1].BaseObject);
    }

    /// <summary>A table no compiled type exists for is the SDK's generic row, with a property per column over it.</summary>
    [Fact]
    public async Task Get_SnmpTable_of_a_table_with_no_compiled_type_returns_the_generic_row()
    {
        await using ISnmpListener tcp = SnmpVariableSet.From(
            [new Varbind(Oid.Parse("1.3.6.1.2.1.6.13.1.1.10.0.0.1.22.10.0.0.2.5000"), SnmpValue.Integer(5))], SnmpMib.Default).Serve();

        PSObject row = Assert.Single(Run($"Get-SnmpTable 127.0.0.1:{tcp.EndPoint.Port} tcpConnTable"));

        Assert.IsType<SnmpRow>(row.BaseObject);
        Assert.Equal("established", Text(row, "tcpConnState"));
    }

    /// <summary>A group of scalars reads as its compiled record, with the one GET C#'s GetValueAsync(SnmpV2Mib.System) sends.</summary>
    [Fact]
    public void Get_SnmpValue_of_a_group_returns_its_record()
    {
        PSObject read = Assert.Single(Run($"Get-SnmpValue {Address} system"));

        Fathom.Mibs.SnmpV2Mib.SystemGroup system = Assert.IsType<Fathom.Mibs.SnmpV2Mib.SystemGroup>(read.BaseObject);
        Assert.Equal("core-1", system.SysName);
        Assert.Equal("a served switch", system.SysDescr);
    }

    /// <summary>Get-SnmpModule is SnapshotAsync: the module as one object, its tables keyed by their typed INDEX.</summary>
    [Fact]
    public void Get_SnmpModule_returns_the_compiled_snapshot()
    {
        Collection<PSObject> read = Run($"$m = Get-SnmpModule -Target {Address} -Module IF-MIB; $m; $m.IfTable[1].IfDescr");

        Assert.IsType<Fathom.Mibs.IfMib.Snapshot>(read[0].BaseObject);
        Assert.Equal("eth0", read[1].BaseObject);
    }

    /// <summary>A module the MIB knows only by name is refused, saying how to compile it — never an empty object.</summary>
    [Fact]
    public void Get_SnmpModule_of_a_module_not_compiled_says_how_to_compile_it()
    {
        using var shell = System.Management.Automation.PowerShell.Create();
        shell.Runspace = _runspace;
        shell.AddScript($"Get-SnmpModule -Target {Address} -Module TCP-MIB");

        Assert.Empty(shell.Invoke());

        ErrorRecord refused = Assert.Single(shell.Streams.Error);
        Assert.Equal("MibModuleNotCompiled", refused.FullyQualifiedErrorId.Split(',')[0]);
        Assert.Contains("Import-SnmpMib", refused.Exception.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A routing neighbour piped to a device cmdlet is the router at its address; an IS-IS adjacency that reports none is
    /// refused naming it -- its system id is never taken for an address, though <c>0102.0304.0506</c> parses as one.
    /// </summary>
    [Fact]
    public void A_piped_IS_IS_neighbour_without_an_address_is_refused_not_read_as_one()
    {
        using var shell = System.Management.Automation.PowerShell.Create();
        shell.Runspace = _runspace;
        shell.AddScript("[Fathom.SnmpRoutingNeighbor]::new('core-1', 'Isis', '0102.0304.0506', $null, 'up', $true, $null) | Get-SnmpValue -Object sysName -Timeout 1s -Retries 0");

        Assert.Empty(shell.Invoke());

        ErrorRecord refused = Assert.Single(shell.Streams.Error);
        Assert.Equal("NeighborNotAddressed", refused.FullyQualifiedErrorId.Split(',')[0]);
        Assert.Contains("isis neighbour '0102.0304.0506' of core-1 reports no address", refused.Exception.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A routing neighbour that lost its type on the way (here Select-Object *) is still read as one: never as the row
    /// whose Target column names the router that reported it, which would read that router once per neighbour.
    /// </summary>
    [Fact]
    public void A_routing_neighbour_that_lost_its_type_is_still_read_as_one()
    {
        using var shell = System.Management.Automation.PowerShell.Create();
        shell.Runspace = _runspace;
        shell.AddScript("[Fathom.SnmpRoutingNeighbor]::new('core-1', 'Isis', '0102.0304.0506', $null, 'up', $true, $null) | Select-Object -Property * | Get-SnmpValue -Object sysName -Timeout 1s -Retries 0");

        Assert.Empty(shell.Invoke());

        ErrorRecord refused = Assert.Single(shell.Streams.Error);
        Assert.Equal("NeighborNotAddressed", refused.FullyQualifiedErrorId.Split(',')[0]);
    }

    /// <summary>A piped routing neighbour is reached at an address, so it takes this call's words as an address does: -User among them.</summary>
    [Fact]
    public void A_piped_routing_neighbour_takes_the_call_s_words()
    {
        using var shell = System.Management.Automation.PowerShell.Create();
        shell.Runspace = _runspace;
        shell.AddScript("[Fathom.SnmpRoutingNeighbor]::new('core-1', 'Ospf', '10.255.0.9', [ipaddress]'192.0.2.9', 'full', $true, $null) | Get-SnmpValue -Object sysName -User nosuch");

        string said;
        try
        {
            shell.Invoke();
            said = string.Join("; ", shell.Streams.Error.Select(e => e.ToString()));
        }
        catch (RuntimeException thrown)
        {
            said = thrown.Message;
        }

        Assert.Contains("'nosuch' is not a user the context declares", said, StringComparison.Ordinal);
    }

    /// <summary>The pipeline is the point: a cmdlet's output is objects, deserialised on reception, so the shell's own verbs compose on names.</summary>
    [Fact]
    public void The_output_composes_with_the_shell()
    {
        Collection<PSObject> counters = Run(
            $"Invoke-SnmpWalk {Address} ifTable | Where-Object {{ $_.Object.Name -like 'ifInOctets.*' }}");

        Assert.Single(counters);
    }

    // ── L1: one rendering rule ─────────────────────────────────────────────────────────────────────

    /// <summary>
    /// <b>L1.</b> A read prints its values the way Get-SnmpTable does — by the object's MIB definition — in the
    /// default view and in a CSV alike: a PhysAddress and a DateAndTime by their DISPLAY-HINT, an enumeration by
    /// its label, an OID by its name.
    /// </summary>
    [Theory]
    [InlineData("ifPhysAddress.1", "00:1A:2B:3C:4D:5E")]
    [InlineData("hrSystemDate.0", "2026-9-14,13:30:0.0,+2:0")]
    [InlineData("ifAdminStatus.1", "down")]
    [InlineData("hrStorageType.1", "hrStorageRam")]
    public void Get_SnmpValue_renders_a_value_by_its_definition(string asked, string expected)
    {
        string shown = string.Concat(Run($"Get-SnmpValue {Address} {asked} | Out-String").Select(line => line.BaseObject));
        string csv = string.Join('\n', Run($"Get-SnmpValue {Address} {asked} | ConvertTo-Csv").Select(line => line.BaseObject));

        Assert.Contains(expected, shown, StringComparison.Ordinal);
        Assert.Contains($"\"{expected}\"", csv, StringComparison.Ordinal);
    }

    [Fact]
    public void Invoke_SnmpWalk_renders_a_value_by_its_definition()
        => Assert.Equal("00:1A:2B:3C:4D:5E", Text(Assert.Single(Run($"Invoke-SnmpWalk {Address} ifPhysAddress")), "Value"));

    /// <summary>
    /// <b>A read's value is what an operator compares, as a table's cell already is.</b> <c>Where-Object Value -gt</c>,
    /// <c>-eq</c> against the text the screen shows, <c>Sort-Object</c>, <c>Measure-Object -Sum</c> and arithmetic all
    /// meet a number, a label, a <see cref="TimeSpan"/> or text -- not the wire value, which compared equal to
    /// nothing and summed to an error. The wire value stays one member away, as <c>Raw</c>.
    /// </summary>
    [Fact]
    public void A_read_value_compares_sorts_and_sums_as_what_it_is()
    {
        Collection<PSObject> got = Run($$"""
            $octets = Get-SnmpValue {{Address}} ifInOctets.1
            $octets.Value -gt 100                                                     # a counter is a number
            $octets.Value * 8
            (Get-SnmpValue {{Address}} ifInOctets.1 | Measure-Object Value -Sum).Sum
            @(Get-SnmpValue {{Address}} sysName.0, sysDescr.0 | Where-Object Value -eq 'core-1').Count   # text is text
            $status = Get-SnmpValue {{Address}} ifAdminStatus.1
            $status.Value -eq 'down'                                                  # an enumeration is its label, as the screen shows it
            $status.Value
            (Get-SnmpValue {{Address}} ifPhysAddress.1).Value                         # a hinted octet string is its rendering
            """);

        Assert.Equal(true, got[0].BaseObject);
        Assert.Equal(4000UL, got[1].BaseObject);
        Assert.Equal(500d, got[2].BaseObject);
        Assert.Equal(1, got[3].BaseObject);
        Assert.Equal(true, got[4].BaseObject);
        Assert.Equal("down", got[5].BaseObject);
        Assert.Equal("00:1A:2B:3C:4D:5E", got[6].BaseObject);
    }

    /// <summary><b>L1.</b> The wire value is still there, typed, for the script that asks what the agent sent: <c>Raw</c>.</summary>
    [Fact]
    public void The_wire_value_is_one_member_away()
    {
        Collection<PSObject> typed = Run($"$s = Get-SnmpValue {Address} ifAdminStatus.1; [long]$s.Raw; $s.Raw.Type; $s.Raw.As[int](); $s.Raw.IsException");

        Assert.Equal(2L, typed[0].BaseObject);                                      // the number behind the label
        Assert.Equal(SmiType.Integer, typed[1].BaseObject);
        Assert.Equal(2, typed[2].BaseObject);
        Assert.Equal(false, typed[3].BaseObject);
    }

    /// <summary>What the agent says is absent has no value to compare: <c>$null</c>, with the reason in <c>Text</c> and <c>Raw</c>.</summary>
    [Fact]
    public void An_absent_instance_has_no_value_and_says_why()
    {
        Collection<PSObject> got = Run($"$s = Get-SnmpValue {Address} sysName.7; $null -eq $s.Value; $s.Text; $s.Raw.IsException");

        Assert.Equal(true, got[0].BaseObject);
        Assert.Equal("noSuchInstance", got[1].BaseObject);
        Assert.Equal(true, got[2].BaseObject);
    }

    /// <summary><b>L2.</b> ConvertTo-Json of a read carries the value as a script reads it: a number as a number, a label as its label.</summary>
    [Fact]
    public void ConvertTo_Json_of_a_read_carries_its_value()
    {
        JsonNode json = JsonNode.Parse((string)Assert.Single(Run($"Get-SnmpValue {Address} ifAdminStatus.1, ifInOctets.1 | Select-Object Target, Text, Value | ConvertTo-Json")).BaseObject)!;

        Assert.Equal("down", (string?)json[0]!["Value"]);
        Assert.Equal("down", (string?)json[0]!["Text"]);
        Assert.Equal(500, (long?)json[1]!["Value"]);
    }

    /// <summary>
    /// <b>A parameter takes several values.</b> <c>-Target a, b</c> is the shell's first idiom (the cmdlet guidelines'
    /// "support arrays for parameters"); it was refused as "'System.Object[]' is not a target".
    /// </summary>
    [Fact]
    public void A_read_takes_several_targets_as_an_array()
    {
        Collection<PSObject> got = Run($"Get-SnmpValue -Target {Address}, {WideAddress} -Object ifDescr.1 | Sort-Object Value | ForEach-Object Value");

        Assert.Equal(["eth0", "eth1"], got.Select(value => (string)value.BaseObject));
    }

    /// <summary>A read says how many times it asks again, as the command line's <c>--retries</c> does: a dark host costs one timeout when told so.</summary>
    [Fact]
    public void A_read_says_its_retries()
    {
        using var shell = System.Management.Automation.PowerShell.Create();
        shell.Runspace = _runspace;
        shell.AddScript("Get-SnmpValue -Target 127.0.0.1:9 -Object sysName.0 -Timeout 200ms -Retries 0");

        shell.Invoke();

        ErrorRecord refused = Assert.Single(shell.Streams.Error);
        Assert.Contains("did not answer within 0.2s", refused.Exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("attempts", refused.Exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Get_SnmpTable_types_an_object_identifier_cell()
        => Assert.Equal(Oid.Parse("1.3.6.1.2.1.25.2.1.2"), Assert.Single(Run($"Get-SnmpTable {Address} hrStorageTable")).Properties["hrStorageType"].Value);

    // ── L7: how an OID shows ───────────────────────────────────────────────────────────────────────

    /// <summary>
    /// <b>L7.</b> An OID is a list of arcs, so a script indexes it — and it reads as dotted text through its
    /// <c>Text</c> member, the same word a sample's rendered value has, without knowing to call ToString().
    /// </summary>
    [Fact]
    public void An_oid_is_a_list_of_arcs_with_a_dotted_text_member()
    {
        InitialSessionState state = InitialSessionState.CreateDefault();
        state.ImportPSModule(Path.Combine(Path.GetDirectoryName(typeof(GetSnmpValueCommand).Assembly.Location)!, "Fathom.Snmp.psd1"));
        using Runspace imported = RunspaceFactory.CreateRunspace(state);
        imported.Open();
        using var shell = System.Management.Automation.PowerShell.Create();
        shell.Runspace = imported;
        shell.AddScript("$oid = (Get-SnmpMibNode -Name sysName).Oid; $oid.Text; $oid.ToString(); $oid[0]; $oid[-1]; $oid.Count; \"name at $($oid.Text)\"");
        Collection<PSObject> got = shell.Invoke();
        Assert.False(shell.HadErrors, string.Join("; ", shell.Streams.Error));

        Assert.Equal("1.3.6.1.2.1.1.5", got[0].BaseObject);
        Assert.Equal("1.3.6.1.2.1.1.5", got[1].BaseObject);
        Assert.Equal(1u, got[2].BaseObject);
        Assert.Equal(5u, got[3].BaseObject);
        Assert.Equal(8, got[4].BaseObject);
        Assert.Equal("name at 1.3.6.1.2.1.1.5", got[5].BaseObject);
    }

    /// <summary>
    /// <b>L7.</b> No view shows an OID as its arcs, <c>{1, 3, 6, 1…}</c> — nor at all: a view names the object
    /// (<c>sysName</c>, a scalar without its one instance), and the OID is the object's, for a script
    /// (<see cref="ModuleMetadataTests"/>).
    /// </summary>
    [Theory]
    [InlineData("Get-SnmpMibNode -Name sysName | Format-Table")]
    [InlineData("Get-SnmpMibNode -Name sysName | Format-List")]
    [InlineData("Get-SnmpValue {0} sysName.0 | Format-List")]
    [InlineData("Get-SnmpValue {0} sysName.0 | Format-Table")]
    public void No_view_shows_an_oid_as_its_arcs_or_at_all(string script)
    {
        // The module as Import-Module loads it -- the manifest, with its format and types files -- not the bare
        // assembly the other tests import, because a view is the manifest's.
        InitialSessionState state = InitialSessionState.CreateDefault();
        state.ImportPSModule(Path.Combine(Path.GetDirectoryName(typeof(GetSnmpValueCommand).Assembly.Location)!, "Fathom.Snmp.psd1"));
        using Runspace imported = RunspaceFactory.CreateRunspace(state);
        imported.Open();
        using var shell = System.Management.Automation.PowerShell.Create();
        shell.Runspace = imported;
        shell.AddScript(string.Format(System.Globalization.CultureInfo.InvariantCulture, script, Address) + " | Out-String -Width 200");
        string shown = string.Concat(shell.Invoke().Select(line => line.BaseObject));
        Assert.False(shell.HadErrors, string.Join("; ", shell.Streams.Error));

        Assert.DoesNotContain("{1, 3", shown, StringComparison.Ordinal);
        Assert.DoesNotContain("1.3.6.1.2.1.1.5", shown, StringComparison.Ordinal);
        Assert.DoesNotContain("sysName.0", shown, StringComparison.Ordinal);
        Assert.Contains("sysName", shown, StringComparison.Ordinal);
    }

    /// <summary>
    /// <b>Get-FathomContext shows what an administrator asks of it.</b> With no view it printed every property: the
    /// MIB's first nodes as record text, the service provider, the configuration's sources and file providers. It shows
    /// where the configuration came from, whether it holds, its environments and targets, how its polls are going, and
    /// how many modules the MIB has.
    /// </summary>
    [Fact]
    public void Get_FathomContext_shows_the_configuration_its_tree_and_its_polls_not_its_plumbing()
    {
        InitialSessionState state = InitialSessionState.CreateDefault();
        state.ImportPSModule(Path.Combine(Path.GetDirectoryName(typeof(GetSnmpValueCommand).Assembly.Location)!, "Fathom.Snmp.psd1"));
        using Runspace imported = RunspaceFactory.CreateRunspace(state);
        imported.Open();
        using var shell = System.Management.Automation.PowerShell.Create();
        shell.Runspace = imported;
        shell.AddScript($"Set-FathomContext -Properties @{{ Environments = @{{ lab = @{{ Targets = @(@{{ Name = 'core-1'; Address = '{Address}' }}) }} }} }}; Get-FathomContext | Out-String -Width 200");
        string shown = string.Concat(shell.Invoke().Select(line => line.BaseObject));
        Assert.False(shell.HadErrors, string.Join("; ", shell.Streams.Error));

        Assert.Matches(@"Environments\s*:\s*lab", shown);
        Assert.Matches(@"Targets\s*:\s*1", shown);
        Assert.Matches(@"Polls\s*:\s*no watches", shown);
        Assert.Matches(@"Receivers\s*:\s*\(none\)", shown);            // none declared reads as none, not as a blank
        Assert.Matches(@"Mib\s*:\s*\d+ modules", shown);
        Assert.DoesNotContain("ServiceProvider", shown, StringComparison.Ordinal);
        Assert.DoesNotContain("MibNode {", shown, StringComparison.Ordinal);

        // With a watch, the polls line is the plane's status: a script block in a view that named a property wrongly
        // would print nothing, so this is held too.
        shell.Commands.Clear();
        shell.AddScript($"Set-FathomContext -Properties @{{ Environments = @{{ lab = @{{ Watches = @('names'); Targets = @(@{{ Name = 'core-1'; Address = '{Address}' }}) }} }}; Watches = @{{ names = @{{ Objects = @('sysName'); Interval = '00:00:01' }} }} }}; Get-FathomContext | Out-String -Width 200");
        string watching = string.Concat(shell.Invoke().Select(line => line.BaseObject));
        Assert.False(shell.HadErrors, string.Join("; ", shell.Streams.Error));
        Assert.Matches(@"Polls\s*:\s*\d+ polls, \d+ answering, \d+ broken, \d+ failures", watching);
    }

    // ── the MIB ────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Get_SnmpMibNode_describes_an_object()
    {
        PSObject node = Assert.Single(Run("Get-SnmpMibNode ifInOctets"));

        Assert.Equal("ifInOctets", Text(node, "Name"));
        Assert.Equal("1.3.6.1.2.1.2.2.1.10", Text(node, "Oid"));
    }

    [Fact]
    public void Get_SnmpMibNode_lists_a_subtree()
        => Assert.True(Run("Get-SnmpMibNode -Subtree system").Count > 5);

    [Fact]
    public void Resolve_SnmpName_goes_both_ways()
    {
        Assert.Equal("1.3.6.1.2.1.1.5", Run("Resolve-SnmpName sysName").Single().BaseObject.ToString());
        Assert.Equal("sysName.0", Run("Resolve-SnmpName 1.3.6.1.2.1.1.5.0").Single().BaseObject.ToString());
    }

    /// <summary>
    /// <b>A walk is emitted as a stream, so the shell can stop it at the wire.</b> PowerShell ends an upstream
    /// command by throwing from <c>WriteObject</c>; that only reaches the walk if the walk is still running
    /// when the row is written. Draining into a list first would make <c>-First 1</c> a lie: every row read,
    /// all but one thrown away.
    /// </summary>
    [Fact]
    public void A_downstream_First_stops_the_walk_at_the_wire()
    {
        string wide = $"127.0.0.1:{_wide.EndPoint.Port}";

        Collection<PSObject> whole = Run($"Invoke-SnmpWalk {wide} ifDescr");
        int askedForAll = _counting.Asked;

        Collection<PSObject> one = Run($"Invoke-SnmpWalk {wide} ifDescr | Select-Object -First 1");
        int askedForOne = _counting.Asked - askedForAll;

        Assert.Equal(60, whole.Count);
        Assert.Single(one);
        Assert.True(
            askedForOne < askedForAll,
            $"one row cost {askedForOne} request(s) and the whole table cost {askedForAll}: the walk did not stop, so the stream is being drained before it is written");
    }

    /// <summary>
    /// Each kind of failure has its own id and category, so a script retries a timeout and not a refusal. Every
    /// failure was <c>SnmpFailed</c>, and a refusal by this process's own policy or a name no MIB defines was
    /// NotSpecified.
    /// </summary>
    [Fact]
    public void Each_kind_of_failure_has_its_own_id_and_category()
    {
        Assert.Equal(("SnmpNoAnswer", System.Management.Automation.ErrorCategory.ConnectionError), Kind(new SnmpUnreachableException("x")));
        Assert.Equal(("SnmpAuthenticationFailed", System.Management.Automation.ErrorCategory.SecurityError), Kind(new SnmpAuthenticationException("x")));
        Assert.Equal(("SnmpRefused", System.Management.Automation.ErrorCategory.PermissionDenied), Kind(new SnmpRefusedException("x")));
        Assert.Equal(("SnmpUnknownObject", System.Management.Automation.ErrorCategory.InvalidArgument), Kind(new SnmpUnknownObjectException("x")));

        static (string, System.Management.Automation.ErrorCategory) Kind(SnmpException failure)
            => (Fathom.PowerShell.SnmpCmdletBase.ErrorId(failure), Fathom.PowerShell.SnmpCmdletBase.Category(failure));
    }

    /// <summary>A target that does not answer is the shell's own error -- SnmpNoAnswer, ConnectionError, the target -- from a read, a walk and a table alike.</summary>
    [Theory]
    [InlineData("Get-SnmpValue 127.0.0.1:1 sysName.0 -TimeoutSeconds 1")]
    [InlineData("Invoke-SnmpWalk 127.0.0.1:1 system -TimeoutSeconds 1")]
    [InlineData("Get-SnmpTable 127.0.0.1:1 ifTable -TimeoutSeconds 1")]
    public void A_dark_target_is_the_same_error_record_from_every_verb(string script)
    {
        using var shell = System.Management.Automation.PowerShell.Create();
        shell.Runspace = _runspace;
        shell.AddScript(script);

        shell.Invoke();

        Assert.True(shell.HadErrors);
        System.Management.Automation.ErrorRecord error = shell.Streams.Error[0];
        Assert.Equal("SnmpNoAnswer", error.FullyQualifiedErrorId.Split(',')[0]);
        Assert.Equal(System.Management.Automation.ErrorCategory.ConnectionError, error.CategoryInfo.Category);
        Assert.NotNull(error.TargetObject);
    }

    /// <summary><b>L6.</b> A timeout under a second is written in milliseconds, as <c>0.5</c> already was in seconds.</summary>
    [Theory]
    [InlineData("500ms", 500)]
    [InlineData("0.5", 500)]
    [InlineData("2s", 2000)]
    [InlineData("1m", 60000)]
    public void Timeout_takes_milliseconds_and_the_other_units(string written, int milliseconds)
    {
        var read = (SnmpVariableSample)Assert.Single(Run($"Get-SnmpValue {Address} sysName.0 -Timeout {written}")).BaseObject;

        Assert.Equal("core-1", read.Text);
        Assert.Equal(TimeSpan.FromMilliseconds(milliseconds), new IntervalTransformationAttribute().Transform(null!, written));
    }

    /// <summary>
    /// <b>An object no MIB defines is written with the type the operator names.</b> Without a definition the value went
    /// out as an OCTET STRING by guess, so an integer write to a vendor OID was refused wrongType where
    /// <c>snmpset host oid i 4</c> works. <c>-Type</c> says what it is; without it, such a write is refused before
    /// anything is sent.
    /// </summary>
    [Fact]
    public async Task Set_SnmpValue_writes_an_object_no_mib_defines_with_the_type_it_is_given()
    {
        await using ISnmpListener vendor = SnmpVariableSet.From(
            [new Varbind(Oid.Parse("1.3.6.1.4.1.99999.7.1.0"), SnmpValue.Integer(1))], SnmpMib.Default).Serve(writeCommunity: "public");
        string at = $"127.0.0.1:{vendor.EndPoint.Port}";

        Collection<PSObject> written = Run($"Set-SnmpValue -Target {at} -Object 1.3.6.1.4.1.99999.7.1.0 -Value 4 -Type Integer -Confirm:$false; (Get-SnmpValue -Target {at} -Object 1.3.6.1.4.1.99999.7.1.0).Raw.AsInt64()");

        Assert.Equal(4L, written[^1].BaseObject);
    }

    [Fact]
    public async Task Set_SnmpValue_refuses_an_object_no_mib_defines_without_a_type_and_sends_nothing()
    {
        var asked = new Counting(new SnmpAgent(SnmpVariableSet.From(
            [new Varbind(Oid.Parse("1.3.6.1.4.1.99999.7.1.0"), SnmpValue.Integer(1))], SnmpMib.Default), community: null, writeCommunity: "public"));
        await using ISnmpListener vendor = asked.Serve();
        using var shell = System.Management.Automation.PowerShell.Create();
        shell.Runspace = _runspace;
        shell.AddScript($"Set-SnmpValue -Target 127.0.0.1:{vendor.EndPoint.Port} -Object 1.3.6.1.4.1.99999.7.1.0 -Value 4 -Confirm:$false");

        shell.Invoke();

        ErrorRecord refused = Assert.Single(shell.Streams.Error);
        Assert.Equal("UntypedValue,Fathom.PowerShell.SetSnmpValueCommand", refused.FullyQualifiedErrorId);
        Assert.Contains("-Type", refused.Exception.Message, StringComparison.Ordinal);
        Assert.Equal(0, asked.Asked);
    }

    /// <summary>An agent that hears every request and answers none, so a read of it lasts as long as its timeout.</summary>
    private sealed class Silent : ISnmpAgent
    {
        private int _heard;

        public int Heard => Volatile.Read(ref _heard);

        public ValueTask<SnmpMessage?> HandleAsync(SnmpMessage request, SnmpRequestContext context, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _heard);
            return ValueTask.FromResult<SnmpMessage?>(null);
        }
    }

    /// <summary>
    /// <b>Ctrl+C reaches every cmdlet that reads.</b> <c>Get-SnmpIdentity</c>, <c>Get-SnmpLink</c> and
    /// <c>Find-SnmpDevice</c> called the SDK without a token and waited for it on the pipeline thread, so stopping one
    /// over a fleet with dark devices in it waited out every timeout first. They run on the engine's own stop token
    /// now, as the reads do: stopped, the request in flight is abandoned at once.
    /// </summary>
    [Theory]
    [InlineData("Get-SnmpIdentity")]
    [InlineData("Get-SnmpLink")]
    [InlineData("Find-SnmpDevice")]
    public async Task Stopping_a_cmdlet_that_explores_abandons_the_request_in_flight(string command)
    {
        var silent = new Silent();
        await using ISnmpListener dark = silent.Serve();
        Run($"Set-FathomContext -Environments @{{ lab = @{{ Timeout = '60s'; Retries = 0; Targets = @(@{{ Name = 'dark'; Address = '127.0.0.1:{dark.EndPoint.Port}' }}) }} }} -Identify @{{ }}");
        int before = silent.Heard;                                                       // the context may have asked on its own account already
        using var shell = System.Management.Automation.PowerShell.Create();
        shell.Runspace = _runspace;
        shell.AddScript(command);

        IAsyncResult running = shell.BeginInvoke();
        Assert.True(await Eventually.TrueAsync(() => silent.Heard > before), "the cmdlet should have asked the target");
        long stopped = System.Diagnostics.Stopwatch.GetTimestamp();
        shell.Stop();

        Assert.True(running.AsyncWaitHandle.WaitOne(TimeSpan.FromSeconds(20)), "a stopped cmdlet should end long before its sixty-second timeout");
        Assert.InRange(System.Diagnostics.Stopwatch.GetElapsedTime(stopped), TimeSpan.Zero, TimeSpan.FromSeconds(20));
    }

    /// <summary>
    /// <b>A day is a day.</b> In argument mode the shell reads an unquoted <c>1d</c> as the decimal literal 1 before any
    /// cmdlet sees it (about_Numeric_Literals: <c>d</c> is decimal, <c>s</c> short, <c>l</c> long), and a bare number
    /// is seconds here -- so <c>-Every 1d</c> ran eighty-six thousand four hundred times too often, silently. The
    /// engine keeps the text the operator typed beside the number it made of it, and the interval is read from that.
    /// Through the binder, because that is where the literal is made: a transformation handed the string <c>"1d"</c>
    /// was always right.
    /// </summary>
    [Theory]
    [InlineData("1d", 86_400)]
    [InlineData("2d", 172_800)]
    [InlineData("30s", 30)]
    [InlineData("90", 90)]
    [InlineData("'1d'", 86_400)]
    public void An_interval_written_with_its_unit_binds_as_that_unit(string written, int seconds)
    {
        var configuration = (FathomConfiguration)Assert.Single(Run($"New-FathomConfiguration | Set-SnmpIdentify -Every {written}")).BaseObject;

        Assert.Equal(TimeSpan.FromSeconds(seconds), configuration.Identify!.Every);
    }

    /// <summary>A numeric literal whose suffix is no unit of time (<c>2l</c> is the long 2) is refused, never read as seconds by guess.</summary>
    [Fact]
    public void A_numeric_literal_with_another_suffix_is_not_an_interval()
    {
        using var shell = System.Management.Automation.PowerShell.Create();
        shell.Runspace = _runspace;
        shell.AddScript("New-FathomConfiguration | Set-SnmpIdentify -Every 2l");

        Assert.Empty(shell.Invoke());
        Assert.Contains("'2l' is not an interval", Assert.Single(shell.Streams.Error).Exception.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// <b>M4.</b> Four thousand objects in one read were one PDU of some 72,000 bytes — more than UDP carries —
    /// and the socket's "Message too long" terminated the pipeline. The read is packed into PDUs that fit, and
    /// every object comes back, once, in the order it was asked.
    /// </summary>
    [Fact]
    public void A_read_of_thousands_of_objects_comes_back_whole_and_in_order()
    {
        Collection<PSObject> read = Run($"$o = 1..4000 | ForEach-Object {{ \"1.3.6.1.4.1.99.$_.0\" }}; Get-SnmpValue {Address} -Object $o");

        Assert.Equal(4000, read.Count);
        Assert.Equal("1.3.6.1.4.1.99.1.0", ((SnmpVariableSample)read[0].BaseObject).Object.Oid.ToString());
        Assert.Equal("1.3.6.1.4.1.99.4000.0", ((SnmpVariableSample)read[^1].BaseObject).Object.Oid.ToString());
    }

    /// <summary>
    /// What cannot be made smaller — a SET is one transaction (RFC 3416 §4.2.5) — and will not fit a datagram
    /// is the shell's own non-terminating error, LimitsExceeded, never a terminating SocketException.
    /// </summary>
    [Fact]
    public void A_write_too_large_for_a_datagram_is_a_non_terminating_limits_error()
    {
        using var shell = System.Management.Automation.PowerShell.Create();
        shell.Runspace = _runspace;
        shell.AddScript($"Set-SnmpValue {Address} sysName.0 ('x' * 70000) -Confirm:$false; 'carried on'");

        Collection<PSObject> output = shell.Invoke();

        Assert.True(shell.HadErrors);
        Assert.Equal("carried on", output[^1].BaseObject);                 // non-terminating: the script went on
        System.Management.Automation.ErrorRecord error = shell.Streams.Error[0];
        Assert.IsType<SnmpMessageSizeException>(error.Exception);
        Assert.Equal(System.Management.Automation.ErrorCategory.LimitsExceeded, error.CategoryInfo.Category);
    }

    /// <summary>
    /// A section is a dynamic parameter because it is a section: <c>Policies</c> and <c>Variables</c> were
    /// added to the options graph and appeared at the prompt with nobody writing a parameter for either. The
    /// policy then shapes the read, which is the whole of the second axis reaching the shell.
    /// </summary>
    [Fact]
    public void The_new_sections_are_parameters_because_they_are_sections()
    {
        Collection<PSObject> parameters = Run("(Get-Command Set-FathomContext).Parameters.Keys");
        Assert.Contains("Policies", parameters.Select(p => p.BaseObject.ToString()));
        Assert.Contains("Watches", parameters.Select(p => p.BaseObject.ToString()));
        Assert.Contains("Environments", parameters.Select(p => p.BaseObject.ToString()));
    }

    /// <summary>A policy given at the prompt reaches the wire: the device answers only the community the policy states.</summary>
    [Fact]
    public void A_policy_at_the_prompt_supplies_the_credential_the_read_uses()
    {
        // The row deliberately carries the wrong community; the policy is what corrects it.
        Collection<PSObject> read = Run($$"""
            Set-FathomContext -Properties @{
                Policies = @{ core = @{ When = 'Name.StartsWith("core-")'; Set = @{ Community = 'public' } } }
                Environments = @{ lab = @{
                    Variables = @( @{ OidPrefix = 'system' } )
                    Scopes = @{ 'dc-a' = @{ Targets = @( @{ Name = 'core-1'; Address = '{{Address}}'; Community = 'wrong' } ) } }
                } }
            }
            (Get-FathomContext).Environments.Targets['core-1'].Variables.Count
            Get-SnmpValue -Target core-1 -Object sysName.0
            """);

        Assert.Equal("1", read[0].BaseObject.ToString());                                  // the root's branch reached the target
        Assert.Equal("core-1", Text(read[1], "Value"));                                    // and the policy's community reached the wire, which "wrong" would not have
    }

    /// <summary>
    /// <b>A MIB is browsed by module, not by walking the OID tree.</b> "What does IF-MIB define?" is the
    /// question an operator has, and the OID tree cannot answer it: a module's objects are scattered across
    /// the tree rather than gathered under one arc, and its upper levels carry no information at all.
    /// </summary>
    [Fact]
    public void A_mib_is_browsed_by_module()
    {
        Collection<PSObject> defined = Run("Get-SnmpMibNode -Module IF-MIB");
        List<string> names = [.. defined.Select(node => Text(node, "Name"))];

        Assert.Contains("ifDescr", names);
        Assert.Contains("ifInOctets", names);
        Assert.DoesNotContain("sysName", names);                                            // that one is SNMPv2-MIB's
        Assert.All(defined, node => Assert.Contains("IF-MIB", Text(node, "Module"), StringComparison.Ordinal));
    }

    /// <summary>A module nothing loaded is an error record naming it, and says how many are loaded.</summary>
    [Fact]
    public void An_unknown_module_is_an_error_record_naming_it()
    {
        using var shell = System.Management.Automation.PowerShell.Create();
        shell.Runspace = _runspace;
        shell.AddScript("Get-SnmpMibNode -Module NO-SUCH-MIB");

        shell.Invoke();

        Assert.True(shell.HadErrors);
        Assert.Contains("NO-SUCH-MIB", shell.Streams.Error[0].ToString(), StringComparison.Ordinal);
    }

    /// <summary><b>L4.</b> A table may be named by its OID, as snmptable allows; its rows say which table they are.</summary>
    [Fact]
    public void Get_SnmpTable_takes_a_table_oid()
    {
        PSObject row = Assert.Single(Run($"Get-SnmpTable {Address} 1.3.6.1.2.1.2.2"));

        Assert.IsType<Fathom.Mibs.IfMib.IfEntry>(row.BaseObject);
        Assert.Equal("eth0", Text(row, "ifDescr"));
    }

    /// <summary><b>L4.</b> A scalar is not a table: an error record saying so, not an empty success.</summary>
    [Fact]
    public void Get_SnmpTable_refuses_a_name_that_is_not_a_table()
    {
        using var shell = System.Management.Automation.PowerShell.Create();
        shell.Runspace = _runspace;
        shell.AddScript($"Get-SnmpTable {Address} sysName");

        Collection<PSObject> rows = shell.Invoke();

        Assert.Empty(rows);
        Assert.True(shell.HadErrors);
        Assert.Contains("'sysName' is not a table", shell.Streams.Error[0].ToString(), StringComparison.Ordinal);
    }

    /// <summary>A name nothing defines is an error record naming it, not an empty result.</summary>
    [Fact]
    public void An_unknown_name_is_an_error_record()
    {
        using var shell = System.Management.Automation.PowerShell.Create();
        shell.Runspace = _runspace;
        shell.AddScript("Get-SnmpMibNode thereIsNoSuchObject");

        shell.Invoke();

        Assert.True(shell.HadErrors);
        Assert.Contains("thereIsNoSuchObject", shell.Streams.Error[0].ToString(), StringComparison.Ordinal);
    }

    // ── templates ──────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Export_SnmpTemplate_writes_a_template_for_what_the_device_implements()
    {
        string yaml = Run($"Export-SnmpTemplate {Address} zabbix -TemplateName Acme").Single().BaseObject.ToString()!;

        Assert.Contains("zabbix_export", yaml, StringComparison.Ordinal);
        Assert.Contains("Acme", yaml, StringComparison.Ordinal);
        Assert.Contains("discovery_rules", yaml, StringComparison.Ordinal);
    }

    // ── the module itself ──────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The manifest names what the assembly compiles, no more and no less. The verbs need no test: they are
    /// named through the <c>Verbs*</c> constants, so an unapproved one would not have built.
    /// </summary>
    [Fact]
    public void The_manifest_exports_exactly_the_compiled_cmdlets()
    {
        string[] exported = [.. Run("Get-Command -Module Fathom.Snmp | Select-Object -ExpandProperty Name").Select(v => v.BaseObject.ToString()!)];
        string[] compiled = [.. typeof(GetSnmpValueCommand).Assembly.GetTypes()
            .Select(t => t.GetCustomAttributes(typeof(CmdletAttribute), false).OfType<CmdletAttribute>().SingleOrDefault())
            .Where(a => a is not null)
            .Select(a => $"{a!.VerbName}-{a.NounName}")];

        Assert.Equal(compiled.Order(), exported.Order());
    }

    /// <summary>
    /// The manifest an operator imports is a manifest PowerShell accepts, and it brings every cmdlet and the
    /// drive, in a session that starts without it. The cases once loaded the assembly directly, which never
    /// parses the .psd1 -- so an invalid key in it (ProvidersToExport, which no PowerShell version accepts) failed
    /// every <c>Import-Module Fathom.Snmp</c> while the suite stayed green. They import the manifest now, since the
    /// types file it names is where a sample gets the value the shell compares.
    /// </summary>
    [Fact]
    public void The_shipped_manifest_imports_and_brings_every_cmdlet_and_the_drive()
    {
        string manifest = Path.Combine(Path.GetDirectoryName(typeof(GetSnmpValueCommand).Assembly.Location)!, "Fathom.Snmp.psd1");
        using Runspace fresh = RunspaceFactory.CreateRunspace(InitialSessionState.CreateDefault());
        fresh.Open();
        using var shell = System.Management.Automation.PowerShell.Create();
        shell.Runspace = fresh;
        shell.AddScript($"Import-Module '{manifest}' -ErrorAction Stop; (Get-Command -Module Fathom.Snmp).Count; (Get-PSProvider Fathom).Name");

        Collection<PSObject> imported = shell.Invoke();

        Assert.False(shell.HadErrors, string.Join("; ", shell.Streams.Error.Select(e => e.ToString())));
        int compiled = typeof(GetSnmpValueCommand).Assembly.GetTypes().Count(t => t.GetCustomAttributes(typeof(CmdletAttribute), false).Length > 0);
        Assert.Equal(compiled.ToString(System.Globalization.CultureInfo.InvariantCulture), imported[0].BaseObject.ToString());
        Assert.Equal("Fathom", imported[1].BaseObject.ToString());
    }

    /// <summary>
    /// <b>The module says the version its assemblies are.</b> Its <c>ModuleVersion</c> and <c>Prerelease</c> were
    /// bumped by hand beside <c>Directory.Build.props</c>, and the gallery publishes what the manifest says: a manifest a
    /// release forgot to bump would publish this build as the last one. PowerShell's prerelease is the package's
    /// suffix without its dots (<c>alpha.6</c> is <c>alpha6</c>).
    /// </summary>
    [Fact]
    public void The_manifest_names_the_version_the_module_is_built_as()
    {
        using var shell = System.Management.Automation.PowerShell.Create();
        shell.AddScript($"Import-PowerShellDataFile -LiteralPath '{Path.Combine(Path.GetDirectoryName(typeof(GetSnmpValueCommand).Assembly.Location)!, "Fathom.Snmp.psd1")}'");
        var manifest = (Hashtable)Assert.Single(shell.Invoke()).BaseObject;
        string prerelease = (string)((Hashtable)((Hashtable)manifest["PrivateData"]!)["PSData"]!)["Prerelease"]!;

        string built = typeof(GetSnmpValueCommand).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .Cast<System.Reflection.AssemblyInformationalVersionAttribute>().Single().InformationalVersion.Split('+')[0];
        string[] parts = built.Split('-', 2);

        Assert.Equal(parts[0], (string)manifest["ModuleVersion"]!);
        Assert.Equal(parts.Length > 1 ? parts[1].Replace(".", string.Empty, StringComparison.Ordinal) : string.Empty, prerelease);
    }

    /// <summary>A write asks first, because it changes a production device.</summary>
    [Fact]
    public void Set_SnmpValue_supports_whatif()
    {
        Run($"Set-SnmpValue {Address} sysName.0 renamed -WhatIf");

        // Nothing changed: -WhatIf described the write instead of doing it.
        Assert.Equal("core-1", Text(Run($"Get-SnmpValue {Address} sysName.0").Single(), "Value"));
    }

    [Fact]
    public void Set_SnmpValue_writes_when_confirmed()
    {
        Run($"Set-SnmpValue {Address} sysName.0 renamed -Confirm:$false");

        Assert.Equal("renamed", Text(Run($"Get-SnmpValue {Address} sysName.0").Single(), "Value"));
    }

    /// <summary><b>L5.</b> An empty string is a value: it is how a DisplayString is cleared, and it used to be refused at binding.</summary>
    [Fact]
    public void Set_SnmpValue_clears_a_string_with_an_empty_value()
    {
        Run($"Set-SnmpValue {Address} sysName.0 '' -Confirm:$false");

        Assert.Equal("", Text(Run($"Get-SnmpValue {Address} sysName.0").Single(), "Value"));
    }

    /// <summary><b>L5.</b> An enumeration takes its label, as it reads.</summary>
    [Theory]
    [InlineData("up")]
    [InlineData("1")]
    public void Set_SnmpValue_takes_an_enumeration_label_or_number(string value)
    {
        Run($"Set-SnmpValue {Address} ifAdminStatus.1 {value} -Confirm:$false");

        Assert.Equal("up", Text(Run($"Get-SnmpValue {Address} ifAdminStatus.1").Single(), "Value"));
    }

    [Fact]
    public void Set_SnmpValue_refuses_a_word_the_enumeration_does_not_name_listing_the_labels()
    {
        using var shell = System.Management.Automation.PowerShell.Create();
        shell.Runspace = _runspace;
        shell.AddScript($"Set-SnmpValue {Address} ifAdminStatus.1 sideways -Confirm:$false");

        shell.Invoke();

        Assert.True(shell.HadErrors);
        Assert.Contains("up(1), down(2), testing(3)", shell.Streams.Error[0].ToString(), StringComparison.Ordinal);
        Assert.Equal("down", Text(Run($"Get-SnmpValue {Address} ifAdminStatus.1").Single(), "Value"));   // nothing was sent
    }

    /// <summary>
    /// A value outside its syntax's range is the same error as one that is not a number at all, for a write and a trap:
    /// <c>99999999999</c> as an Integer32 escaped as a raw overflow, with no error ID. An uptime TimeTicks cannot carry is
    /// refused rather than wrapped.
    /// </summary>
    [Theory]
    [InlineData("Set-SnmpValue {0} -Object 1.3.6.1.4.1.99999.7.1.0 -Value 99999999999 -Type Integer -Confirm:$false", "InvalidSnmpValue")]
    [InlineData("Send-SnmpTrap -Target 127.0.0.1:9 -Notification linkDown -Varbind @{{ 'ifIndex.2' = '99999999999' }} -WhatIf", "InvalidSnmpValue")]
    [InlineData("Send-SnmpTrap -Target 127.0.0.1:9 -Notification coldStart -Uptime 500d -WhatIf", "UptimeOutOfRange")]
    public void A_value_or_an_uptime_out_of_range_is_a_named_error(string script, string id)
    {
        using var shell = System.Management.Automation.PowerShell.Create();
        shell.Runspace = _runspace;
        shell.AddScript(string.Format(System.Globalization.CultureInfo.InvariantCulture, script, Address));

        try { shell.Invoke(); }
        catch (RuntimeException terminating) { Assert.StartsWith(id, terminating.ErrorRecord.FullyQualifiedErrorId, StringComparison.Ordinal); return; }

        Assert.True(shell.HadErrors);
        Assert.StartsWith(id, shell.Streams.Error[0].FullyQualifiedErrorId, StringComparison.Ordinal);
    }

    // ── the context ────────────────────────────────────────────────────────────────────────────────

    /// <summary>A session has a root from the start: the empty configuration, realised.</summary>
    [Fact]
    public void A_fresh_session_has_a_context()
    {
        var context = (FathomContext)Run("Get-FathomContext").Single().BaseObject;

        Assert.Empty(context.Environments.Targets);
        Assert.Null(context.Plane);
        Assert.NotEmpty(context.Mib);
    }

    /// <summary>
    /// <b>Get-FathomConfiguration: as written, as in force, and one target's words</b> — each with where it came
    /// from, and none carrying the community the configuration says.
    /// </summary>
    [Fact]
    public void Get_FathomConfiguration_names_each_keys_source_and_each_words_origin_and_withholds_secrets()
    {
        Run($"Set-FathomContext -Properties {Configuration}; (Get-FathomContext).Set('Environments:lab:Timeout', '00:00:03')");

        var written = (FathomConfiguration)Run("Get-FathomConfiguration").Single().BaseObject;
        FathomEffectiveValue[] keys = [.. Run("Get-FathomConfiguration -Effective").Select(o => (FathomEffectiveValue)o.BaseObject)];
        FathomEffectiveSetting[] words = [.. Run("Get-FathomConfiguration -Target core-1").Select(o => (FathomEffectiveSetting)o.BaseObject)];

        Assert.Equal("***", written.Environments["lab"].Scopes["dc-a"].Targets[0].Community);
        Assert.Equal("code", keys.Single(k => k.Key == "Environments:lab:Interval").Source);
        Assert.Equal(("00:00:03", "code"), (keys.Single(k => k.Key == "Environments:lab:Timeout").Value, keys.Single(k => k.Key == "Environments:lab:Timeout").Source));
        Assert.Equal(("00:00:03", "environment lab"), (words.Single(w => w.Setting == "Timeout").Value, words.Single(w => w.Setting == "Timeout").Origin));
        Assert.Equal(("***", "target row"), (words.Single(w => w.Setting == "Community").Value, words.Single(w => w.Setting == "Community").Origin));
        Assert.DoesNotContain(keys, k => k.Value == "public");
        Assert.DoesNotContain(words, w => w.Value == "public");
    }

    /// <summary>The session's root: a hashtable is the configuration, and -Properties is the hatch that takes it whole.</summary>
    [Fact]
    public void A_properties_hashtable_sets_the_sessions_context_and_Get_FathomContext_returns_it()
    {
        var context = (FathomContext)Run($"Set-FathomContext -PassThru -Properties {Configuration}").Single().BaseObject;

        Assert.Equal("lab", context.Environments["lab"].Name);
        Assert.Equal("core-1", context.Environments["lab"].Scopes["dc-a"]["core-1"].Target.Name);
        Assert.NotNull(context.Plane);
        Assert.Same(context, Run("Get-FathomContext").Single().BaseObject);
    }

    /// <summary>
    /// The configuration's top-level keys are Set-FathomContext's parameters — read from the shape the SDK generated
    /// for the configuration, so nothing here restates them — each typed as the key is.
    /// </summary>
    [Fact]
    public void The_configurations_keys_are_Set_FathomContexts_parameters()
    {
        Dictionary<string, Type> parameters = Run("(Get-Command Set-FathomContext).Parameters.Values | ForEach-Object { $_ }")
            .Select(p => (ParameterMetadata)p.BaseObject)
            .ToDictionary(p => p.Name, p => p.ParameterType);

        string[] keys = [.. FathomConfigurationJson.Default.FathomConfiguration.Properties.Where(p => !p.IsExtensionData).Select(p => p.Name)];
        Assert.All(keys, key => Assert.Contains(key, parameters.Keys));
        Assert.Equal(typeof(IDictionary), parameters["Environments"]);
        Assert.Equal(typeof(IDictionary), parameters["Watches"]);
        Assert.Equal(typeof(IDictionary), parameters["Policies"]);
        Assert.Equal(typeof(IDictionary), parameters["Logging"]);
    }

    /// <summary>The keys given one by one realise the very configuration the hashtable does.</summary>
    [Fact]
    public void Keys_given_as_parameters_realise_the_same_configuration_as_the_hashtable()
    {
        var fromHashtable = (FathomContext)Run($"Set-FathomContext -PassThru -Properties {Configuration}").Single().BaseObject;
        string hashtable = FathomConfiguration.ToJson(fromHashtable.Options);

        var fromKeys = (FathomContext)Run($$"""
            Set-FathomContext -PassThru `
                -Environments @{ lab = @{ Interval = '00:00:05'; Scopes = @{ 'dc-a' = @{ Targets = @( @{ Name = 'core-1'; Address = '{{Address}}'; Community = 'public' } ) } } } } `
                -Watches @{ system = @{ Objects = @('sysName.0'); Interval = '00:00:05' } }
            """).Single().BaseObject;

        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(hashtable), JsonNode.Parse(FathomConfiguration.ToJson(fromKeys.Options))),
            $"{hashtable}\n-- is not --\n{FathomConfiguration.ToJson(fromKeys.Options)}");
    }

    /// <summary>The context is the configuration, so it is a layer: the piped context with one word changed.</summary>
    [Fact]
    public void Keys_given_as_parameters_layer_over_the_piped_context()
    {
        Run($"Set-FathomContext -Properties {Configuration}");

        var layered = (FathomContext)Run("Get-FathomContext | Set-FathomContext -Logging @{ Level = 'Warning' } -PassThru").Single().BaseObject;

        Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Warning, layered.Options.Logging?.Level);
        Assert.Equal("lab", layered.Environments["lab"].Name);
        Assert.Equal("core-1", layered.Environments["lab"].Scopes["dc-a"]["core-1"].Target.Name);
        Assert.NotNull(layered.Plane);
    }

    /// <summary>Keys alone write the current context in place: same object, new configuration, and what follows it follows.</summary>
    [Fact]
    public void Keys_alone_write_the_current_context_in_place()
    {
        var before = (FathomContext)Run($"Set-FathomContext -PassThru -Properties {Configuration}").Single().BaseObject;

        Run("Set-FathomContext -Logging @{ Level = 'Warning' } -Channels @{ spare = @{ Address = '10.0.0.99' } }");

        var after = (FathomContext)Run("Get-FathomContext").Single().BaseObject;
        Assert.Same(before, after);
        Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Warning, after.Options.Logging?.Level);
        Assert.Equal("lab", after.Environments["lab"].Name);
        Assert.Equal("10.0.0.99", after.Channels.Create("spare").Target.ResolvedEndPoint.Address.ToString());
        Assert.Equal("Warning", Run("(Get-FathomContext)['Logging:Level']").Single().BaseObject);
    }

    /// <summary>
    /// A duration written the way an operator writes one — <c>30s</c>, <c>5m</c> — binds wherever in the
    /// configuration it sits, not only at the root: an environment's <c>Interval = '30s'</c> is thirty seconds, not
    /// the thirty days a bare number would be read as.
    /// </summary>
    [Fact]
    public void A_duration_with_its_unit_binds_anywhere_in_the_configuration()
    {
        var context = (FathomContext)Run($"Set-FathomContext -PassThru -Environments @{{ lab = @{{ Interval = '30s'; Targets = @( @{{ Name = 'core-1'; Address = '{Address}' }} ) }} }} -Watches @{{ system = @{{ Objects = @('sysName.0'); Interval = '5m' }} }}").Single().BaseObject;

        Assert.Equal(TimeSpan.FromSeconds(30), context.Options.Environments["lab"].Interval);
        Assert.Equal(TimeSpan.FromMinutes(5), context.Options.Watches["system"].Interval);
    }

    /// <summary>The tree follows the configuration: a target written in place is in the tree, and reads through it, at once.</summary>
    [Fact]
    public void A_target_written_in_place_is_in_the_tree_at_once()
    {
        var context = (FathomContext)Run($"Set-FathomContext -PassThru -Properties {Configuration}").Single().BaseObject;

        Run($"Set-FathomContext -Environments @{{ lab = @{{ Interval = '00:00:05'; Scopes = @{{ 'dc-a' = @{{ Targets = @( @{{ Name = 'core-1'; Address = '{Address}' }}, @{{ Name = 'core-2'; Address = '{Address}'; Community = 'public-too' }} ) }} }} }} }}");

        Assert.Same(context, Run("Get-FathomContext").Single().BaseObject);
        Assert.Equal(["core-1", "core-2"], context.Environments.Targets.Select(target => target.Name));
        Assert.Equal("core-1", Text(Run("Get-SnmpValue core-2 sysName.0").Single(), "Value"));
        Assert.NotNull(context.Plane);
    }

    /// <summary>A file given as the configuration is watched: save it, and the session's tree follows, the context unchanged.</summary>
    [Fact]
    public async Task A_configuration_file_is_watched_and_the_tree_follows_a_save()
    {
        string folder = Directory.CreateTempSubdirectory("fathom-doc-").FullName;
        try
        {
            string file = Path.Combine(folder, "fathom.json");
            File.WriteAllText(file, $$"""{ "Fathom": { "Environments": { "lab": { "Interval": "00:00:10", "Scopes": { "dc-a": { "Targets": [ { "Name": "core-1", "Address": "{{Address}}" } ] } } } } } }""");
            var context = (FathomContext)Run($"Set-FathomContext -PassThru -Path '{file}'").Single().BaseObject;
            Assert.Equal(TimeSpan.FromSeconds(10), context.Options.Environments["lab"].Interval);

            File.WriteAllText(file, $$"""{ "Fathom": { "Environments": { "lab": { "Interval": "00:00:05", "Scopes": { "dc-a": { "Targets": [ { "Name": "core-1", "Address": "{{Address}}" }, { "Name": "core-2", "Address": "{{Address}}", "Community": "public-too" } ] } } } } } }""");

            bool followed = false;
            for (int i = 0; i < 200 && !followed; i++)
            {
                followed = context.Environments.Targets.Count == 2 && context.Options.Environments["lab"].Interval == TimeSpan.FromSeconds(5);
                if (!followed) await Task.Delay(50);
            }

            Assert.True(followed, "the saved file should reach the tree within ten seconds");
            Assert.Same(context, Run("Get-FathomContext").Single().BaseObject);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>The context reads like any configuration: keys by path, sections, the reload token.</summary>
    [Fact]
    public void The_context_is_the_configuration()
    {
        var context = (FathomContext)Run($"Set-FathomContext -PassThru -Properties {Configuration}").Single().BaseObject;

        Assert.Equal("00:00:05", context["Environments:lab:Interval"]);
        Assert.Equal("sysName.0", context["Watches:system:Objects:0"]);
        Assert.Equal(Address, context.GetSection("Environments:lab:Scopes:dc-a:Targets:0")["Address"]);
        Assert.Contains("Watches", context.GetChildren().Select(c => c.Key));
        Assert.Equal("00:00:05", Run("(Get-FathomContext)['Environments:lab:Interval']").Single().BaseObject);
    }

    /// <summary>A typo in a key is refused at Set-FathomContext, naming the key, not at the first read.</summary>
    [Fact]
    public void A_typo_in_the_configuration_is_refused_naming_the_key()
    {
        using var shell = System.Management.Automation.PowerShell.Create();
        shell.Runspace = _runspace;
        shell.AddScript("Set-FathomContext -Watches @{ system = @{ Objcets = 'sysName.0' } }");

        shell.Invoke();

        Assert.True(shell.HadErrors);
        Assert.Contains("Objcets", shell.Streams.Error[0].ToString(), StringComparison.Ordinal);
    }

    // ── the context, read ──────────────────────────────────────────────────────────────────────────

    /// <summary>A target's name in the context is a target: its address, community and channel come from the configuration.</summary>
    [Fact]
    public void A_target_named_in_the_context_reads_through_the_context()
    {
        Run($"Set-FathomContext -Properties {Configuration}");

        PSObject read = Run("Get-SnmpValue core-1 sysName.0").Single();

        Assert.Equal("core-1", Text(read, "Value"));
        Assert.Equal("core-1", Text(read, "Target"));
    }

    /// <summary>The tree pipes into a read: every target node is a device, so the shell's pipeline is the fan-out.</summary>
    /// <summary>
    /// Two names on one address, in different scopes, are two targets: each reads by its name. The later one
    /// was dropped from the tree, and its name fell through to DNS.
    /// </summary>
    [Fact]
    public void Every_target_a_file_names_reads_by_its_name_even_two_on_one_address()
    {
        string file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"three-{Guid.NewGuid():N}.yaml");
        File.WriteAllText(file, $"""
            Fathom:
              Environments:
                lab:
                  Scopes:
                    a:
                      Targets:
                      - {"{"} Name: ta, Address: '{Address}' {"}"}
                    b:
                      Targets:
                      - {"{"} Name: tb, Address: '127.0.0.1:{_wide.EndPoint.Port}' {"}"}
                    c:
                      Targets:
                      - {"{"} Name: tc, Address: '{Address}' {"}"}
            """);
        try
        {
            PSObject read = Assert.Single(Run($"Set-FathomContext -Path '{file}'; Get-SnmpValue -Target tc -Object sysName.0"));

            Assert.Equal("tc", Text(read, "Target"));
            Assert.Equal("core-1", Text(read, "Value"));
        }
        finally
        {
            Run($"Set-FathomContext -Properties {Configuration}");
            File.Delete(file);
        }
    }

    /// <summary>
    /// A word given beside the context's devices is this call's, however the devices arrive: by name, or as the nodes of
    /// a piped scope. A piped node took the configuration's words alone, so <c>-Community</c>, <c>-Timeout</c> and
    /// <c>-Retries</c> applied to <c>-Target core-1</c> and were dropped from <c>$scope | Get-SnmpValue</c> -- found
    /// timing a dark device in the lab, whose 1 s override took the configuration's 2 s.
    /// </summary>
    [Fact]
    public async Task A_piped_scopes_devices_take_this_calls_words_as_a_named_one_does()
    {
        await using ISnmpListener guarded = SnmpVariableSet.From([new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("guarded"))], SnmpMib.Default).Serve(community: "secret");
        try
        {
            Run($"Set-FathomContext -Properties @{{ Environments = @{{ lab = @{{ Community = 'public'; Timeout = '1s'; Retries = 0; Targets = @(@{{ Name = 'guarded'; Address = '127.0.0.1:{guarded.EndPoint.Port}' }}) }} }} }}");

            PSObject read = Assert.Single(Run("(Get-FathomContext).Environments | Get-SnmpValue -Object sysName.0 -Community secret"));

            Assert.Equal("guarded", Text(read, "Value"));
        }
        finally
        {
            Run($"Set-FathomContext -Properties {Configuration}");
        }
    }

    /// <summary>
    /// A bad save to a followed file keeps the last good configuration live and says which key (M8); the next good
    /// save is taken; a deleted file keeps its targets and says so.
    /// </summary>
    [Fact]
    public void A_bad_save_to_a_followed_file_keeps_the_last_good_configuration_and_warns()
    {
        string file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"followed-{Guid.NewGuid():N}.yaml");
        string Lab(string interval) => $"""
            Fathom:
              Environments:
                lab:
                  Interval: {interval}
                  Targets:
                  - {"{"} Name: core-1, Address: '{Address}' {"}"}
            """;
        const string Until = "$deadline = (Get-Date).AddSeconds(15); while ({0} -and (Get-Date) -lt $deadline) {{ Start-Sleep -Milliseconds 100 }}";
        File.WriteAllText(file, Lab("00:00:05"));
        try
        {
            Run($"Set-FathomContext -Path '{file}'; $ctx = Get-FathomContext");

            File.WriteAllText(file, Lab("banana"));
            Run(string.Format(System.Globalization.CultureInfo.InvariantCulture, Until, "$null -eq $ctx.ConfigurationError"));
            Assert.Equal("core-1", Text(Run("Get-SnmpValue -Target core-1 -Object sysName.0").Single(), "Value"));   // still live
            string warned = string.Join("\n", Run("Get-FathomContext 3>&1 | Where-Object { $_ -is [System.Management.Automation.WarningRecord] } | ForEach-Object Message").Select(item => item.ToString()));
            Assert.Contains("Environments:lab:Interval", warned, StringComparison.Ordinal);

            File.WriteAllText(file, Lab("00:00:07"));
            Run(string.Format(System.Globalization.CultureInfo.InvariantCulture, Until, "$null -ne $ctx.ConfigurationError"));
            Assert.Equal("00:00:07", Run("$ctx.Options.Environments['lab'].Interval.ToString()").Single().ToString());

            File.Delete(file);
            Run(string.Format(System.Globalization.CultureInfo.InvariantCulture, Until, "$null -eq $ctx.ConfigurationError"));
            Assert.Equal("core-1", Text(Run("Get-SnmpValue -Target core-1 -Object sysName.0").Single(), "Value"));   // its targets kept
        }
        finally
        {
            File.Delete(file);
        }
    }

    /// <summary>
    /// Every view of the context withholds its secrets -- Format-List, ConvertTo-Json, the indexer, ToDictionary()
    /// -- while a read still speaks the community and an export with -IncludeSecret still writes it (M12).
    /// </summary>
    [Fact]
    public void The_contexts_views_withhold_its_secrets()
    {
        string folder = Directory.CreateTempSubdirectory("fathom-ps-").FullName;
        try
        {
            Run($"Set-FathomContext -Properties {Configuration}; Set-FathomContext -Security @{{ Users = @(@{{ Name = 'ops'; Auth = 'HmacSha1'; AuthPassword = 'auth-secret-1'; Priv = 'Aes128'; PrivKey = '00112233445566778899AABBCCDDEEFF' }}) }}");

            string views = string.Join("\n", Run("""
                $ctx = Get-FathomContext
                $ctx.Options | ConvertTo-Json -Depth 12
                $ctx.Options.Security.Users | Format-List * | Out-String
                $ctx.Options.Environments['lab'].Scopes['dc-a'].Targets | Format-Table * | Out-String
                $ctx['Environments:lab:Scopes:dc-a:Targets:0:Community']
                $ctx['Security:Users:0:AuthPassword']
                $ctx.ToDictionary() | ConvertTo-Json -Depth 12
                """).Select(item => item.ToString()));

            Assert.DoesNotContain("public", views, StringComparison.Ordinal);
            Assert.DoesNotContain("auth-secret-1", views, StringComparison.Ordinal);
            Assert.DoesNotContain("00112233445566778899AABBCCDDEEFF", views, StringComparison.Ordinal);
            Assert.Contains("***", views, StringComparison.Ordinal);

            Assert.Equal("core-1", Text(Run("Get-SnmpValue -Target core-1 -Object sysName.0").Single(), "Value"));   // the channel still has it
            string path = Path.Combine(folder, "working.yaml");
            Run($"(Get-FathomContext).Options | Export-FathomConfiguration -Path '{path}' -IncludeSecret");
            Assert.Contains("auth-secret-1", File.ReadAllText(path), StringComparison.Ordinal);                       // asked for, deliberately
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private const string TwoUsers = "@{ Security = @{ Users = @(@{ Name = 'a'; Auth = 'HmacMd5'; AuthKey = '00112233445566778899AABBCCDDEEFF'; Priv = 'Des'; PrivKey = 'FFEEDDCCBBAA99887766554433221100' }, @{ Name = 'b'; Auth = 'HmacSha1'; AuthPassword = 'bbbbbbbbbb' }) } }";
    private const string OneUser = "Set-FathomContext -Security @{ Users = @(@{ Name = 'c'; Auth = 'HmacSha256'; AuthPassword = 'cccccccccc' }) }";
    private const string Users = "(Get-FathomContext).Options.Security.Users | ForEach-Object { '{0}|{1}|{2}|{3}' -f $_.Name, $_.AuthKey, $_.Priv, $_.PrivKey }";

    /// <summary>
    /// A section written in place replaces the section: user <c>c</c> written over <c>a</c> and <c>b</c> is the
    /// one user, carrying nothing of <c>a</c>'s keys. It was merged by position, so <c>c</c> took them.
    /// </summary>
    [Fact]
    public void A_section_written_in_place_replaces_the_section_on_a_context_made_from_a_hashtable()
    {
        Assert.Equal(["c||None|"], Run($"Set-FathomContext -Properties {TwoUsers}; {OneUser}; {Users}").Select(item => item.ToString()));
    }

    /// <summary>And over a followed file, a list written in place is the whole list: the file's users are hidden, never merged into the written one.</summary>
    [Fact]
    public void A_list_written_in_place_over_a_followed_file_never_takes_the_files_items()
    {
        string file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"users-{Guid.NewGuid():N}.yaml");
        File.WriteAllText(file, """
            Fathom:
              Security:
                Users:
                - { Name: a, Auth: HmacMd5, AuthKey: 00112233445566778899AABBCCDDEEFF, Priv: Des, PrivKey: FFEEDDCCBBAA99887766554433221100 }
                - { Name: b, Auth: HmacSha1, AuthPassword: bbbbbbbbbb }
            """);
        try
        {
            Assert.Equal(["c||None|"], Run($"Set-FathomContext -Path '{file}'; {OneUser}; {Users}").Select(item => item.ToString()));
        }
        finally
        {
            Run($"Set-FathomContext -Properties {Configuration}");
            File.Delete(file);
        }
    }

    /// <summary>A target removed by writing the environments stays removed when another environment is written.</summary>
    [Fact]
    public void Environments_written_in_place_replace_the_environments()
    {
        Run($"Set-FathomContext -Properties {Configuration}");
        Run($"Set-FathomContext -Environments @{{ lab = @{{ Targets = @( @{{ Name = 'core-2'; Address = '{Address}' }} ) }} }}");
        Assert.Equal(["core-2"], Run("(Get-FathomContext).Environments.Targets.Name").Select(item => item.ToString()));

        Run($"Set-FathomContext -Environments @{{ other = @{{ Targets = @( @{{ Name = 'far-1'; Address = '{Address}' }} ) }} }}");
        Assert.Equal(["far-1"], Run("(Get-FathomContext).Environments.Targets.Name").Select(item => item.ToString()));
    }

    /// <summary>A name the context does not hold, and no host answers to, is reported as that — not as a DNS failure.</summary>
    [Fact]
    public void An_unknown_target_name_is_reported_as_no_target_in_the_context()
    {
        Run($"Set-FathomContext -Properties {Configuration}");
        using var shell = System.Management.Automation.PowerShell.Create();
        shell.Runspace = _runspace;
        shell.AddScript("Get-SnmpValue -Target no-such-target.invalid -Object sysName.0");

        try { shell.Invoke(); }
        catch (RuntimeException) { /* a terminating error is reported the same way */ }

        ErrorRecord error = Assert.Single(shell.Streams.Error);
        Assert.StartsWith("no target named 'no-such-target.invalid' in the context", error.ToString(), StringComparison.Ordinal);
        Assert.Equal(ErrorCategory.ObjectNotFound, error.CategoryInfo.Category);
    }

    [Fact]
    public void The_tree_pipes_into_a_read()
    {
        Run($"Set-FathomContext -Properties {Configuration}");

        Assert.Equal("core-1", Text(Run("(Get-FathomContext).Environments | Get-SnmpValue -Object sysName.0").Single(), "Value"));
        Assert.Equal("core-1", Text(Run("(Get-FathomContext).Environments.Targets | Get-SnmpValue -Object sysName.0").Single(), "Value"));
        Assert.Equal("core-1", Text(Run("'core-1' | Get-SnmpValue -Object sysName.0").Single(), "Value"));
    }

    /// <summary>Tab completes the configuration's keys, the context's targets, environments, scopes and sink kinds, and the MIB's names.</summary>
    [Theory]
    [InlineData("Set-FathomContext -Env", "Environments")]
    [InlineData("Set-FathomContext -Wat", "Watches")]
    [InlineData("Get-SnmpValue -Target co", "core-1")]
    [InlineData("Get-SnmpValue core-1 -Object sysNa", "sysName")]
    [InlineData("Invoke-SnmpWalk core-1 ifTa", "ifTable")]
    [InlineData("Get-SnmpMibNode -Subtree sysUpT", "sysUpTime")]
    [InlineData("Add-SnmpTarget -Environment l", "lab")]
    [InlineData("Add-SnmpTarget -Environment lab -Scope d", "dc-a")]
    [InlineData("Get-SnmpLink -Scope lab/d", "lab/dc-a")]
    [InlineData("Add-FathomSink -Kind lo", "log")]
    public void The_shell_completes_keys_targets_and_names(string typed, string expected)
    {
        Run($"Set-FathomContext -Properties {Configuration}");
        using var shell = System.Management.Automation.PowerShell.Create();
        shell.Runspace = _runspace;

        CommandCompletion completion = CommandCompletion.CompleteInput(typed, typed.Length, null, shell);

        Assert.Contains(completion.CompletionMatches, m => m.CompletionText.TrimStart('-') == expected);
    }

    /// <summary>
    /// An import is a word in the configuration — Mibs.Modules gains the path — and the context is realised again
    /// from it, so what the session resolves is what its configuration says. Files pipe in from Get-ChildItem.
    /// </summary>
    [Fact]
    public void Import_SnmpMib_is_a_word_in_the_configuration()
    {
        string folder = Directory.CreateTempSubdirectory("fathom-mibs-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "ACME-MIB.mib"), AcmeMib);

            Run($"Get-ChildItem '{folder}' -Filter *.mib | Import-SnmpMib");

            var context = (FathomContext)Run("Get-FathomContext").Single().BaseObject;
            Assert.Contains(context.Options.Mibs!.Modules, m => m.EndsWith("ACME-MIB.mib", StringComparison.Ordinal));
            Assert.Equal("1.3.6.1.4.1.9999.1.1", Run("Resolve-SnmpName acmeSerial").Single().BaseObject.ToString());
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>
    /// A wildcard path imports what it matches, and an import of many files realises the session once: piped one by
    /// one, each file rebuilt and restarted the whole context.
    /// </summary>
    [Fact]
    public void Import_SnmpMib_takes_a_wildcard_and_realises_the_session_once()
    {
        string folder = Directory.CreateTempSubdirectory("fathom-mibs-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "ACME-ONE-MIB.mib"), AcmeMib.Replace("ACME-MIB", "ACME-ONE-MIB", StringComparison.Ordinal));
            File.WriteAllText(Path.Combine(folder, "ACME-TWO-MIB.mib"), AcmeMib.Replace("ACME-MIB", "ACME-TWO-MIB", StringComparison.Ordinal)
                .Replace("acme", "beta", StringComparison.Ordinal).Replace("9999", "9998", StringComparison.Ordinal));
            object before = Run("Get-FathomContext").Single().BaseObject;

            Run($"Import-SnmpMib -Path '{Path.Combine(folder, "*.mib")}'");

            var after = (FathomContext)Run("Get-FathomContext").Single().BaseObject;
            Assert.NotSame(before, after);
            Assert.Equal(2, after.Options.Mibs!.Modules.Count(m => m.StartsWith(folder, StringComparison.Ordinal)));
            Assert.Equal("1.3.6.1.4.1.9998.1.1", Run("Resolve-SnmpName betaSerial").Single().BaseObject.ToString());
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>
    /// <b>An imported module is types.</b> Import-SnmpMib compiles it — parse, generate, compile, sign, reported as
    /// progress and completed — writes the assembly to <c>Mibs.Assemblies</c>, and a table of it then reads as its
    /// compiled records, a group as its record and the module as its snapshot.
    /// </summary>
    [Fact]
    public async Task Import_SnmpMib_compiles_the_module_into_types_with_progress()
    {
        string folder = Directory.CreateTempSubdirectory("fathom-mibs-").FullName;
        await using ISnmpListener acme = SnmpVariableSet.From(
        [
            new Varbind(Oid.Parse("1.3.6.1.4.1.9999.1.1.0"), SnmpValue.OctetString("SN-42"u8.ToArray())),
            new Varbind(Oid.Parse("1.3.6.1.4.1.9999.2.1.2.1"), SnmpValue.Integer(1200)),
            new Varbind(Oid.Parse("1.3.6.1.4.1.9999.2.1.3.1"), SnmpValue.Integer(2)),
        ], SnmpMib.Default).Serve();
        try
        {
            string path = Path.Combine(folder, "ACME-MIB.mib");
            File.WriteAllText(path, AcmeFanMib);
            using var shell = System.Management.Automation.PowerShell.Create();
            shell.Runspace = _runspace;
            shell.AddScript($"Import-SnmpMib -Path '{path}'");
            shell.Invoke();
            Assert.False(shell.HadErrors, string.Join("; ", shell.Streams.Error));

            string at = $"127.0.0.1:{acme.EndPoint.Port}";
            PSObject fan = Assert.Single(Run($"Get-SnmpTable {at} acmeFanTable"));
            Collection<PSObject> group = Run($"(Get-SnmpValue {at} acmeSystem).AcmeSerial; (Get-SnmpModule -Target {at} -Module ACME-MIB).AcmeFanTable[1].AcmeFanSpeed");
            var context = (FathomContext)Run("Get-FathomContext").Single().BaseObject;

            Assert.Equal("Fathom.Mibs.AcmeMib+AcmeFanEntry", fan.BaseObject.GetType().FullName);
            Assert.Equal("Failed", Text(fan, "acmeFanState"));
            Assert.Equal(["SN-42", "1200"], group.Select(item => item.BaseObject.ToString()));
            Assert.Contains(context.Options.Mibs!.Assemblies, assembly => assembly.EndsWith("Fathom.Mibs.ACME-MIB.dll", StringComparison.Ordinal));
            Assert.Contains(shell.Streams.Progress, record => record.StatusDescription.Contains("compile ACME-MIB", StringComparison.Ordinal));
            Assert.Equal(ProgressRecordType.Completed, shell.Streams.Progress[^1].RecordType);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>A file that is not a MIB is a designed error naming it, and the session keeps its context.</summary>
    [Fact]
    public void Import_SnmpMib_of_a_file_that_does_not_compile_says_so_and_keeps_the_context()
    {
        string folder = Directory.CreateTempSubdirectory("fathom-mibs-").FullName;
        try
        {
            string path = Path.Combine(folder, "NOT-A-MIB.mib");
            File.WriteAllText(path, "this is not a MIB");

            (string error, bool kept) = Refused($"Import-SnmpMib -Path '{path}'");

            Assert.Contains("holds no MIB module", error, StringComparison.Ordinal);
            Assert.True(kept, "the session lost its context");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>The same file imported twice is one word in the configuration: the modules list is a set of paths.</summary>
    [Fact]
    public void Import_SnmpMib_twice_lists_the_file_once()
    {
        string folder = Directory.CreateTempSubdirectory("fathom-mibs-").FullName;
        try
        {
            string path = Path.Combine(folder, "ACME-MIB.mib");
            File.WriteAllText(path, AcmeMib);

            Run($"Import-SnmpMib -Path '{path}'; Import-SnmpMib -Path '{path}'");

            var context = (FathomContext)Run("Get-FathomContext").Single().BaseObject;
            Assert.Single(context.Options.Mibs!.Modules, m => m.EndsWith("ACME-MIB.mib", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary><b>L3.</b> An imported object's DESCRIPTION reaches the node, and Get-SnmpMibNode's list view shows it.</summary>
    [Fact]
    public void Get_SnmpMibNode_lists_an_imported_description()
    {
        string folder = Directory.CreateTempSubdirectory("fathom-mibs-").FullName;
        try
        {
            string path = Path.Combine(folder, "ACME-MIB.mib");
            File.WriteAllText(path, AcmeMib);

            string listed = string.Concat(Run($"Import-SnmpMib -Path '{path}'; Get-SnmpMibNode -Name acmeSerial | Format-List | Out-String").Select(line => line.BaseObject));

            Assert.Matches(@"Description\s*:\s*The chassis serial number\.", listed);
            Assert.Matches(@"Module\s*:\s*ACME-MIB", listed);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>What a failing command said, and whether the session's context survived it.</summary>
    private (string Error, bool Kept) Refused(string script)
    {
        Run($"Set-FathomContext -Properties {Configuration}");
        object before = Run("Get-FathomContext").Single().BaseObject;

        using var shell = System.Management.Automation.PowerShell.Create();
        shell.Runspace = _runspace;
        shell.AddScript(script);
        string error;
        try
        {
            shell.Invoke();
            error = string.Join("; ", shell.Streams.Error.Select(e => e.ToString()));
        }
        catch (RuntimeException thrown)
        {
            error = thrown.Message;
        }

        return (error, ReferenceEquals(before, Run("Get-FathomContext").Single().BaseObject));
    }

    /// <summary>A module path that is not there is refused as a path, and the session keeps its context (M7).</summary>
    [Fact]
    public void Import_SnmpMib_of_a_path_that_is_not_there_says_so()
    {
        (string error, bool kept) = Refused("Import-SnmpMib -Path ./nope.mib");

        Assert.Contains("nope.mib", error, StringComparison.Ordinal);
        Assert.DoesNotContain("Parameter 'source'", error, StringComparison.Ordinal);
        Assert.True(kept, "the session lost its context");
    }

    /// <summary>A configuration that cannot start says why -- here a v3 user nothing declares -- and the session keeps its context (M7).</summary>
    [Fact]
    public void Set_FathomContext_that_cannot_start_says_why_and_keeps_the_context()
    {
        (string error, bool kept) = Refused(
            "Set-FathomContext -Properties @{ Environments = @{ lab = @{ User = 'ghost'; Targets = @(@{ Name = 'core-1'; Address = '127.0.0.1' }) } } }");

        Assert.Contains("ghost", error, StringComparison.Ordinal);
        Assert.DoesNotContain("Parameter 'source'", error, StringComparison.Ordinal);
        Assert.True(kept, "the session lost its context");
    }

    /// <summary>A glob in Mibs.Directories, which the configuration reference configurations, imports what it matches (M7).</summary>
    [Fact]
    public void A_glob_in_Mibs_Directories_imports_what_it_matches()
    {
        string folder = Directory.CreateTempSubdirectory("fathom-mibs-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "ACME-MIB.mib"), AcmeMib);

            Run($"Set-FathomContext -Properties @{{ Mibs = @{{ Directories = @('{folder}/*.mib') }} }}");

            Assert.Equal("1.3.6.1.4.1.9999.1.1", Run("Resolve-SnmpName acmeSerial").Single().BaseObject.ToString());
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>Two runspaces are two sessions: what one sets, the other cannot see.</summary>
    [Fact]
    public void Two_runspaces_have_their_own_contexts()
    {
        InitialSessionState state = InitialSessionState.CreateDefault();
        state.ImportPSModule(Path.Combine(Path.GetDirectoryName(typeof(GetSnmpValueCommand).Assembly.Location)!, "Fathom.Snmp.psd1"));   // as Import-Module loads it: the manifest, with its types and format files
        using Runspace other = RunspaceFactory.CreateRunspace(state);
        other.Open();

        Run($"Set-FathomContext -Properties {Configuration}");

        using var shell = System.Management.Automation.PowerShell.Create();
        shell.Runspace = other;
        var theirs = (FathomContext)shell.AddScript("Get-FathomContext").Invoke().Single().BaseObject;
        Assert.Empty(theirs.Environments.Targets);
        Assert.Equal("lab", ((FathomContext)Run("Get-FathomContext").Single().BaseObject).Environments["lab"].Name);
    }

    /// <summary>The configuration with a one-second watch on sysName.0 and one rule on it, at a level, under a logging word.</summary>
    private string Ruled(string level, string logging = "") => $$"""
        @{
            Environments = @{ lab = @{ Scopes = @{ 'dc-a' = @{ Targets = @( @{ Name = 'core-1'; Address = '{{Address}}'; Community = 'public' } ) } } } }
            Watches = @{ system = @{ Objects = @('sysName.0'); Interval = '00:00:01'; Rules = @( @{ When = 'Object.Name == "sysName.0"'; Level = '{{level}}'; Message = 'RULE-FIRED sysName seen' } ) } }
            {{logging}}
        }
        """;

    private sealed record Streams(List<WarningRecord> Warning, List<InformationRecord> Information);

    private (Collection<PSObject> Output, Streams Streams) RunWithStreams(string script)
    {
        using var shell = System.Management.Automation.PowerShell.Create();
        shell.Runspace = _runspace;
        shell.AddScript(script);
        Collection<PSObject> results = shell.Invoke();
        Assert.False(shell.HadErrors, string.Join("; ", shell.Streams.Error.Select(e => e.ToString())));
        return (results, new Streams([.. shell.Streams.Warning], [.. shell.Streams.Information]));
    }

    /// <summary>
    /// <b>A rule is seen where it fires (M3).</b> The context's log records reach the shell's own streams: a
    /// Warning rule matching while <c>Watch-SnmpValue</c> runs is a warning record of that cmdlet, live.
    /// </summary>
    [Fact]
    public void A_rule_firing_during_Watch_SnmpValue_is_a_warning_record()
    {
        Run($"Set-FathomContext -Properties {Ruled("Warning")}");

        (Collection<PSObject> samples, Streams streams) = RunWithStreams("Watch-SnmpValue -First 3");

        Assert.Equal(3, samples.Count);
        Assert.Contains(streams.Warning, w => w.Message.StartsWith("RULE-FIRED sysName seen: lab/dc-a/core-1 sysName.0 = core-1", StringComparison.Ordinal));
    }

    /// <summary>
    /// <b>-Verbose says how a read went.</b> The wire's records — the request, its reply — are the shell's quiet ones,
    /// since a failed read is already the cmdlet's error record; asked for, they are the cmdlet's verbose records,
    /// and the next read without the switch says nothing of them.
    /// </summary>
    [Fact]
    public void A_read_with_Verbose_writes_its_wire_as_verbose_records()
    {
        using var verbose = System.Management.Automation.PowerShell.Create();
        verbose.Runspace = _runspace;
        verbose.AddScript($"Get-SnmpValue -Target {Address} -Object sysName.0 -Verbose");
        Assert.Single(verbose.Invoke());

        using var quiet = System.Management.Automation.PowerShell.Create();
        quiet.Runspace = _runspace;
        quiet.AddScript($"Get-SnmpValue -Target {Address} -Object sysName.0; Get-FathomContext | Out-Null");
        quiet.Invoke();

        Assert.Contains(verbose.Streams.Verbose, record => record.Message.StartsWith("GetRequest to ", StringComparison.Ordinal) && record.Message.Contains("request-id", StringComparison.Ordinal));
        Assert.DoesNotContain(quiet.Streams.Verbose, record => record.Message.StartsWith("GetRequest to ", StringComparison.Ordinal));
        Assert.DoesNotContain(quiet.Streams.Debug, record => record.Message.StartsWith("GetRequest to ", StringComparison.Ordinal));
    }

    /// <summary>A receiver on a free loopback port, and a trap and an inform sent to it with Send-SnmpTrap, as core-1 would send them.</summary>
    private const string TrapAndInform = """
        Set-FathomContext -Receivers @{ traps = @{ Bind = '127.0.0.1:0'; Buffer = 16 } }
        $manager = (Get-FathomContext).Receivers.Create('traps').EndPoint.ToString()
        Send-SnmpTrap -Target $manager -Notification linkDown -Varbind @{ 'ifIndex.2' = 2 }
        Send-SnmpTrap -Target $manager -Notification linkDown -Varbind @{ 'ifIndex.2' = 2 } -Inform

        """;

    /// <summary>
    /// <b>Send-SnmpTrap types its varbinds by the MIB</b>, as Set-SnmpValue types a value: an enumeration by its label,
    /// in the order an ordered dictionary gives them, with the uptime it was told.
    /// </summary>
    [Fact]
    public void Send_SnmpTrap_types_its_varbinds_by_the_MIB_and_carries_the_uptime_given()
    {
        Collection<PSObject> received = Run("""
            Set-FathomContext -Receivers @{ traps = @{ Bind = '127.0.0.1:0'; Buffer = 16 } }
            $manager = (Get-FathomContext).Receivers.Create('traps').EndPoint.ToString()
            Send-SnmpTrap -Target $manager -Notification linkDown -Varbind ([ordered]@{ 'ifIndex.2' = 2; 'ifAdminStatus.2' = 'down' }) -Uptime 42s
            Receive-SnmpTrap -First 1 -Timeout 10s
            """);

        SnmpNotification notification = Assert.IsType<SnmpNotification>(Assert.Single(received).BaseObject);
        Assert.Equal(PduType.TrapV2, notification.Kind);
        Assert.Equal(TimeSpan.FromSeconds(42), notification.Uptime);
        Assert.Equal(
            [new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.1.2"), SnmpValue.Integer(2)), new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.7.2"), SnmpValue.Integer(2))],
            notification.Varbinds);
    }

    /// <summary>An inform nobody acknowledges is the manager's failure, non-terminating as a device's is, with the id a script matches.</summary>
    [Fact]
    public void An_inform_nobody_acknowledges_is_a_non_terminating_error()
    {
        using var shell = System.Management.Automation.PowerShell.Create();
        shell.Runspace = _runspace;
        shell.AddScript("Send-SnmpTrap -Target 127.0.0.1:9 -Notification coldStart -Inform -Timeout 200ms -Retries 0; 'went on'");

        Collection<PSObject> output = shell.Invoke();

        Assert.Equal("went on", Assert.Single(output).BaseObject);
        ErrorRecord error = Assert.Single(shell.Streams.Error);
        Assert.StartsWith("SnmpNoAnswer", error.FullyQualifiedErrorId, StringComparison.Ordinal);
        Assert.Equal(ErrorCategory.ConnectionError, error.CategoryInfo.Category);
        Assert.Contains("did not acknowledge", error.Exception.Message, StringComparison.Ordinal);
    }

    /// <summary>A name the MIB defines as anything but a notification is the operator's slip, refused before anything is sent.</summary>
    [Fact]
    public void Send_SnmpTrap_refuses_a_name_that_is_not_a_notification()
    {
        using var shell = System.Management.Automation.PowerShell.Create();
        shell.Runspace = _runspace;
        shell.AddScript("Send-SnmpTrap -Target 127.0.0.1:9 -Notification sysName");

        shell.Invoke();

        ErrorRecord refused = Assert.Single(shell.Streams.Error);
        Assert.StartsWith("NotANotification", refused.FullyQualifiedErrorId, StringComparison.Ordinal);
        Assert.Contains("sysName is a Scalar, not a notification", refused.Exception.Message, StringComparison.Ordinal);
    }

    /// <summary>-WhatIf says what it would send, and sends nothing: the receiver hears nothing.</summary>
    [Fact]
    public void Send_SnmpTrap_WhatIf_sends_nothing()
    {
        Collection<PSObject> received = Run("""
            Set-FathomContext -Receivers @{ traps = @{ Bind = '127.0.0.1:0'; Buffer = 16 } }
            $manager = (Get-FathomContext).Receivers.Create('traps').EndPoint.ToString()
            Send-SnmpTrap -Target $manager -Notification coldStart -WhatIf
            Receive-SnmpTrap -Timeout 300ms
            """);

        Assert.Empty(received);
    }

    /// <summary>
    /// <b>A notification is one object on the pipeline, named by the MIB.</b> It is also the list of its varbinds,
    /// which a script's output unrolls; the cmdlet writes each whole, and the shell reads it as <c>Notification</c>
    /// and <c>Payload</c>.
    /// </summary>
    [Fact]
    public void Receive_SnmpTrap_writes_each_notification_whole_and_named()
    {
        Collection<PSObject> received = Run(TrapAndInform + "Receive-SnmpTrap -First 2 -Timeout 10s");

        Assert.Equal(2, received.Count);
        Assert.All(received, notification =>
        {
            Assert.IsType<SnmpNotification>(notification.BaseObject);
            Assert.Equal("linkDown", notification.Properties["Notification"].Value);
            Assert.Equal("ifIndex.2 = 2", notification.Properties["Payload"].Value);
        });
        Assert.Equal([PduType.TrapV2, PduType.InformRequest], received.Select(n => ((SnmpNotification)n.BaseObject).Kind));
    }

    /// <summary>At the prompt a notification is a row of its view, never the varbinds it also is.</summary>
    [Fact]
    public void Receive_SnmpTrap_shows_a_notification_as_one_row()
    {
        string shown = string.Concat(Run(TrapAndInform + "Receive-SnmpTrap traps -First 2 -Timeout 10s | Out-String -Width 200").Select(line => line.BaseObject));

        Assert.Contains("Notification", shown, StringComparison.Ordinal);
        Assert.Contains("TrapV2", shown, StringComparison.Ordinal);
        Assert.Contains("InformRequest", shown, StringComparison.Ordinal);
        Assert.Equal(2, shown.Split('\n').Count(line => line.Contains("linkDown", StringComparison.Ordinal) && line.Contains("ifIndex.2 = 2", StringComparison.Ordinal)));
    }

    /// <summary>
    /// <b>Listening has an end you choose, and lets the receiver go.</b> Nothing arriving within <c>-Timeout</c> is
    /// no error, and the cursor is given back: the receiver has one reader at a time, and the next command reads it.
    /// </summary>
    [Fact]
    public void Receive_SnmpTrap_times_out_quietly_and_lets_the_receiver_go()
    {
        Collection<PSObject> received = Run("""
            Set-FathomContext -Receivers @{ traps = @{ Bind = '127.0.0.1:0' } }
            Receive-SnmpTrap -Timeout 200ms
            Receive-SnmpTrap -Timeout 200ms
            """);

        Assert.Empty(received);
    }

    /// <summary>A context with no receiver says how to declare one, rather than listening on nothing.</summary>
    [Fact]
    public void Receive_SnmpTrap_without_a_receiver_says_how_to_declare_one()
    {
        using var shell = System.Management.Automation.PowerShell.Create();
        shell.Runspace = _runspace;
        shell.AddScript($"Set-FathomContext -Properties {Configuration}; Receive-SnmpTrap");

        Assert.Empty(shell.Invoke());

        ErrorRecord refused = Assert.Single(shell.Streams.Error);
        Assert.Contains("declares no receiver", refused.Exception.Message, StringComparison.Ordinal);
    }

    /// <summary>The configuration's Logging words decide what reaches the streams: Information is recorded by default, and not under Level Warning.</summary>
    [Fact]
    public void The_configurations_logging_level_decides_what_reaches_the_streams()
    {
        Run($"Set-FathomContext -Properties {Ruled("Information")}");
        (_, Streams shown) = RunWithStreams("Watch-SnmpValue -First 3");

        Run($"Set-FathomContext -Properties {Ruled("Information", "Logging = @{ Level = 'Warning' }")}");
        (_, Streams quiet) = RunWithStreams("Watch-SnmpValue -First 3");

        Assert.Contains(shown.Information, i => i.MessageData.ToString()!.StartsWith("RULE-FIRED", StringComparison.Ordinal) && i.Tags.Contains("Fathom"));
        Assert.DoesNotContain(quiet.Information, i => i.MessageData.ToString()!.StartsWith("RULE-FIRED", StringComparison.Ordinal));
    }

    /// <summary>
    /// <b>The context is the host, so it redacts.</b> Identifying a device logs the target as structured state,
    /// community included; what reaches the shell has the <c>[Secret]</c> members erased, and the community is nowhere in it.
    /// </summary>
    [Fact]
    public async Task A_secret_in_a_log_record_is_erased_before_it_reaches_the_shell()
    {
        const string Secret = "sekrit-community-4711";
        await using ISnmpListener identified = SnmpVariableSet.From(new Fathom.Mibs.SnmpV2Mib.SystemGroup { SysDescr = "a served switch", SysName = "core-9", SysObjectID = Oid.Parse("1.3.6.1.4.1.8072.3.2.10"), SysUpTime = TimeSpan.FromMinutes(1) }).Serve();
        Run($$"""Set-FathomContext -Properties @{ Environments = @{ lab = @{ Targets = @( @{ Name = 'core-9'; Address = '127.0.0.1:{{identified.EndPoint.Port}}'; Community = '{{Secret}}' } ) } } }""");

        (_, Streams streams) = RunWithStreams("Get-SnmpIdentity");

        InformationRecord record = Assert.Single(streams.Information, i => i.MessageData is FathomLogRecord { Id.Id: 1020 });
        var logged = (FathomLogRecord)record.MessageData;
        Assert.Contains(logged.StructuredState, p => p.Key.EndsWith("Community", StringComparison.Ordinal) && string.IsNullOrEmpty(p.Value));
        Assert.DoesNotContain(logged.StructuredState, p => p.Value?.Contains(Secret, StringComparison.Ordinal) == true);
        Assert.DoesNotContain(Secret, logged.Message, StringComparison.Ordinal);
    }

    private const string AcmeFanMib = """
        ACME-MIB DEFINITIONS ::= BEGIN

        IMPORTS
            MODULE-IDENTITY, OBJECT-TYPE, Integer32
                FROM SNMPv2-SMI
            DisplayString
                FROM SNMPv2-TC;

        acmeMIB MODULE-IDENTITY
            LAST-UPDATED "202601010000Z"
            ORGANIZATION "Acme Networks"
            CONTACT-INFO "noc@example.invalid"
            DESCRIPTION  "Acme private objects."
            ::= { enterprises 9999 }

        acmeSystem   OBJECT IDENTIFIER ::= { acmeMIB 1 }

        acmeSerial OBJECT-TYPE
            SYNTAX      DisplayString (SIZE (0..64))
            MAX-ACCESS  read-only
            STATUS      current
            DESCRIPTION "The chassis serial number."
            ::= { acmeSystem 1 }

        acmeFanTable OBJECT-TYPE
            SYNTAX      SEQUENCE OF AcmeFanEntry
            MAX-ACCESS  not-accessible
            STATUS      current
            DESCRIPTION "The fans."
            ::= { acmeMIB 2 }

        acmeFanEntry OBJECT-TYPE
            SYNTAX      AcmeFanEntry
            MAX-ACCESS  not-accessible
            STATUS      current
            DESCRIPTION "One fan."
            INDEX       { acmeFanIndex }
            ::= { acmeFanTable 1 }

        AcmeFanEntry ::= SEQUENCE { acmeFanIndex Integer32, acmeFanSpeed Integer32, acmeFanState INTEGER }

        acmeFanIndex OBJECT-TYPE
            SYNTAX      Integer32 (1..64)
            MAX-ACCESS  not-accessible
            STATUS      current
            DESCRIPTION "The fan's number."
            ::= { acmeFanEntry 1 }

        acmeFanSpeed OBJECT-TYPE
            SYNTAX      Integer32
            UNITS       "rpm"
            MAX-ACCESS  read-only
            STATUS      current
            DESCRIPTION "How fast it turns."
            ::= { acmeFanEntry 2 }

        acmeFanState OBJECT-TYPE
            SYNTAX      INTEGER { ok(1), failed(2) }
            MAX-ACCESS  read-only
            STATUS      current
            DESCRIPTION "Whether it turns."
            ::= { acmeFanEntry 3 }

        END
        """;

    private const string AcmeMib = """
        ACME-MIB DEFINITIONS ::= BEGIN

        IMPORTS
            MODULE-IDENTITY, OBJECT-TYPE, Counter32
                FROM SNMPv2-SMI
            DisplayString
                FROM SNMPv2-TC;

        acmeMIB MODULE-IDENTITY
            LAST-UPDATED "202601010000Z"
            ORGANIZATION "Acme Networks"
            CONTACT-INFO "noc@example.invalid"
            DESCRIPTION  "Acme private objects."
            ::= { enterprises 9999 }

        acmeSystem   OBJECT IDENTIFIER ::= { acmeMIB 1 }

        acmeSerial OBJECT-TYPE
            SYNTAX      DisplayString (SIZE (0..64))
            MAX-ACCESS  read-only
            STATUS      current
            DESCRIPTION "The chassis serial number."
            ::= { acmeSystem 1 }

        END
        """;
}
