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
        state.ImportPSModule(Path.Combine(Path.GetDirectoryName(typeof(GetSnmpValueCommand).Assembly.Location)!, "Fathom.Snmp.psd1"));   // as Import-Module loads it: the manifest, with its types and format files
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

    /// <summary>
    /// <b>One unusable item in a piped list is that item's error.</b> A name nothing answers to, in the middle of a
    /// list, used to end the run before anything was read: the name is resolved as the pipeline delivers it, and its
    /// refusal was a terminating error. So the list a migration most needs read -- one with a decommissioned host in
    /// it -- was the one that could not be. The refusal is the item's own record, and the rest are read.
    /// </summary>
    [Fact]
    public void A_name_that_does_not_resolve_in_a_piped_list_is_one_error_and_the_rest_are_read()
    {
        (Collection<PSObject> read, IReadOnlyList<ErrorRecord> errors) = Invoke($"'{Address}', 'no-such-host.invalid', '{Address}' | Get-SnmpValue -Object sysName.0");

        Assert.Equal(2, read.Count);
        ErrorRecord refused = Assert.Single(errors);
        Assert.Equal(ErrorCategory.ObjectNotFound, refused.CategoryInfo.Category);
        Assert.Equal("no-such-host.invalid", refused.TargetObject);
        Assert.StartsWith("TargetNotFound", refused.FullyQualifiedErrorId, StringComparison.Ordinal);
    }

    /// <summary>
    /// <b>A blank cell is a value not given.</b> A row from Import-Csv binds its columns by name and an empty cell
    /// arrives as the empty string: a blank Community was sent as an empty community (the agent stays silent), a blank
    /// Timeout refused to bind, and a blank Retries became 0. Each now reads as the parameter's default.
    /// </summary>
    [Fact]
    public async Task A_blank_cell_in_a_row_is_the_parameters_default()
    {
        await using ISnmpListener strict = SnmpVariableSet.From(
            [new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-2"u8.ToArray()))], SnmpMib.Default).Serve(community: "public");

        (Collection<PSObject> read, IReadOnlyList<ErrorRecord> errors) = Invoke(
            $"'Address,Community,Timeout,Retries,Version,User', '127.0.0.1:{strict.EndPoint.Port},,,,,' | ConvertFrom-Csv | Get-SnmpValue -Object sysName.0");

        Assert.Empty(errors);
        Assert.Equal("core-2", Assert.Single(read).Properties["Value"].Value?.ToString());
    }

    /// <summary>A row with no device column, among rows that have one: its error, and the others are read.</summary>
    [Fact]
    public void A_row_without_a_device_column_does_not_end_the_rows_beside_it()
    {
        (Collection<PSObject> read, IReadOnlyList<ErrorRecord> errors) = Invoke($"[pscustomobject]@{{ Site = 'hq' }}, [pscustomobject]@{{ Address = '{Address}' }} | Get-SnmpValue -Object sysName.0");

        Assert.Single(read);
        Assert.Contains("ComputerName", Assert.Single(errors).Exception.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// <b>Any object names its device by a property, as a row does.</b> A directory's computer object, an inventory
    /// tool's record, a class a script declared: none is a <c>[pscustomobject]</c>, and each was refused as "not a
    /// target" although it carried the same <c>Address</c> or <c>DNSHostName</c> a spreadsheet row would.
    /// </summary>
    [Fact]
    public void A_typed_object_names_its_device_by_a_property()
    {
        Collection<PSObject> read = Run($$"""
            class Computer { [string]$DNSHostName; [string]$Site }
            [Computer]@{ DNSHostName = '{{Address}}'; Site = 'hq' } | Get-SnmpValue -Object sysName.0
            """);

        Assert.Equal("core-1", Property(Assert.Single(read), "Value"));
    }

    /// <summary>
    /// <b>A test answers; it does not fail.</b> <c>Test-SnmpTarget</c> writes nothing to the error stream
    /// (PHILOSOPHY-APPLIED §4), and a name nothing answers to is the first thing it is asked about:
    /// <c>Import-Csv hosts.csv | Test-SnmpTarget | Where-Object -Not Answers</c> is how the decommissioned are found.
    /// </summary>
    [Fact]
    public void A_test_of_a_name_that_does_not_resolve_answers_that_it_does_not()
    {
        (Collection<PSObject> probes, IReadOnlyList<ErrorRecord> errors) = Invoke($"'no-such-host.invalid', '{Address}' | Test-SnmpTarget | Sort-Object -Property Answers");

        Assert.Empty(errors);
        Assert.Equal(2, probes.Count);
        Assert.Equal(false, Property(probes[0], "Answers"));
        Assert.Equal("no-such-host.invalid", Property(probes[0], "Target"));
        Assert.Contains("no-such-host.invalid", (string)Property(probes[0], "Error")!, StringComparison.Ordinal);
        Assert.Equal(true, Property(probes[1], "Answers"));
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
                        core-1:
                          Address: {Address}
                          Community: public
            """);

        Collection<PSObject> read = Run($"Set-FathomContext -Path '{_yaml}'; Get-SnmpValue core-1 sysName.0");

        Assert.Equal("core-1", Property(Assert.Single(read), "Value")!.ToString());
    }

    /// <summary>
    /// <b>One name in two environments is refused, and the path says which.</b> The first of the two answered for both: a
    /// read was another device's as if right, and a write went to it.
    /// </summary>
    [Fact]
    public async Task A_name_two_environments_share_is_refused_and_a_path_or_the_piped_target_is_the_one_meant()
    {
        await using ISnmpListener globex = SnmpVariableSet.From([new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("globex-1"u8.ToArray()))], SnmpMib.Default).Serve();
        Run($"""
            New-FathomContext | Set-FathomContext
            Add-FathomEnvironment acme | Out-Null; Add-FathomEnvironment globex | Out-Null
            Add-SnmpTarget core-1 {Address} -Environment acme | Out-Null
            Add-SnmpTarget core-1 127.0.0.1:{globex.EndPoint.Port} -Environment globex | Out-Null
            """);

        foreach (string verb in new[] { "Get-SnmpValue core-1 sysName", "Set-SnmpValue core-1 sysName -Value x -Confirm:$false" })
        {
            (Collection<PSObject> output, IReadOnlyList<ErrorRecord> errors) = Invoke(verb);
            Assert.Empty(output);
            ErrorRecord refused = Assert.Single(errors);
            Assert.StartsWith("AmbiguousTarget", refused.FullyQualifiedErrorId, StringComparison.Ordinal);
            Assert.Contains("acme/core-1 or globex/core-1", refused.Exception.Message, StringComparison.Ordinal);
        }

        Assert.Equal("globex-1", Property(Assert.Single(Run("Get-SnmpValue globex/core-1 sysName")), "Text"));
        Assert.Equal(["core-1", "globex-1"], Run("Get-SnmpTarget core-1 | Get-SnmpValue -Object sysName").Select(read => (string)Property(read, "Text")!).Order(StringComparer.Ordinal));     // the devices are asked at once and answer in any order
    }

    [Theory]
    [InlineData("([ipaddress]'127.0.0.1') | Test-SnmpTarget -Timeout 200ms -Retries 0", "127.0.0.1:161")]
    [InlineData("Test-SnmpTarget -Target ([ipaddress]'127.0.0.1') -Timeout 200ms -Retries 0", "127.0.0.1:161")]
    [InlineData("Test-SnmpTarget -Target ([ipaddress[]]('127.0.0.1')) -Timeout 200ms -Retries 0", "127.0.0.1:161")]
    public void An_ipaddress_is_the_address_it_shows(string script, string endPoint)
        => Assert.Equal(endPoint, Property(Assert.Single(Run(script)), "EndPoint")?.ToString());

    /// <summary>A configuration is read in the invariant culture, so what a shell writes into one is written in it: a German 2.5 was 25.</summary>
    [Fact]
    public void A_policys_words_mean_the_same_where_a_decimal_is_written_with_a_comma()
    {
        PSObject set = Assert.Single(Run("""
            $before = [cultureinfo]::CurrentCulture
            $comma = [cultureinfo]::InvariantCulture.Clone()                       # German's comma, without German: the suite may run with no cultures installed
            $comma.NumberFormat.NumberDecimalSeparator = ','
            $comma.NumberFormat.NumberGroupSeparator = '.'
            [cultureinfo]::CurrentCulture = $comma
            try {
                New-FathomContext | Set-FathomContext
                (Add-FathomPolicy r -Effect Modify -Set @{ Rate = 2.5; Timeout = 1.5; Breaker = @{ FailureRatio = 0.25; BreakDuration = 30 } }).Set
            } finally { [cultureinfo]::CurrentCulture = $before }
            """));
        var words = Assert.IsType<FathomPolicySetOptions>(set.BaseObject);

        Assert.Equal((2.5, 0.25), (words.Rate, words.Breaker!.FailureRatio));
        Assert.Equal((TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(30)), (words.Timeout, words.Breaker.BreakDuration));
    }

    // ── beta round 2: a session's configuration is never lost, half taken, or leaked ─────────────────────

    private const string TwoTargets = "Fathom:\n  Environments:\n    lab:\n      Targets:\n        core-1: { Address: 10.0.0.1 }\n        core-2: { Address: 10.0.0.2 }\n";

    private (string File, string Folder) Followed(string text)
    {
        string folder = Directory.CreateTempSubdirectory("fathom-ps-").FullName;
        string file = Path.Combine(folder, "fathom.yaml");
        File.WriteAllText(file, text);
        Assert.Empty(Invoke($"$ctx = New-FathomContext -Path '{file}'").Errors);
        return (file, folder);
    }

    private void Ended(string folder)
    {
        Invoke("$ctx.Dispose()");
        Directory.Delete(folder, recursive: true);
    }

    private ErrorRecord Refused(string script) => Assert.Single(Invoke(script).Errors);

    /// <summary>Another's target, saved to the file meanwhile, is in the file beside this session's (beta PSX-002).</summary>
    [Fact]
    public void Save_keeps_what_somebody_else_added_to_the_file()
    {
        (string file, string folder) = Followed(TwoTargets);
        try
        {
            Invoke("Add-SnmpTarget core-3 10.0.0.3 -Environment lab -Context $ctx");
            File.WriteAllText(file, TwoTargets + "        hand: { Address: 10.0.0.9 }\n");

            Assert.Empty(Invoke("Save-FathomContext -Context $ctx").Errors);

            string saved = File.ReadAllText(file);
            Assert.All(["core-1", "core-2", "core-3", "hand"], name => Assert.Contains(name, saved, StringComparison.Ordinal));
        }
        finally { Ended(folder); }
    }

    /// <summary>
    /// A secret laid over the file is not saved into it (beta PSX-003): the overlay's community is in force and stays the
    /// overlay's, and a copy written elsewhere says what it lacks.
    /// </summary>
    [Fact]
    public void Save_leaves_a_secret_laid_over_the_file_where_it_is()
    {
        (string file, string folder) = Followed(TwoTargets);
        try
        {
            Invoke("$ctx.Dispose()");
            File.WriteAllText(Path.Combine(folder, "fathom.Production.yaml"), "Fathom:\n  Environments:\n    lab:\n      Targets:\n        core-1: { Community: laid-over }\n");
            Assert.Empty(Invoke($"$ctx = New-FathomContext -Path '{file}'; Set-FathomEnvironment lab -Interval 30s -Context $ctx; Save-FathomContext -Context $ctx").Errors);

            string saved = File.ReadAllText(file);
            Assert.DoesNotContain("laid-over", saved, StringComparison.Ordinal);
            Assert.Contains("00:00:30", saved, StringComparison.Ordinal);
            Assert.Equal("laid-over", Assert.Single(Invoke("(Get-FathomConfiguration -AsHashtable -IncludeSecret -Context $ctx).Environments.lab.Targets.'core-1'.Community").Output).ToString());

            string copy = Path.Combine(folder, "copy.json");
            string warned = Assert.Single(Invoke($"Save-FathomContext -Path '{copy}' -Context $ctx 3>&1").Output).ToString();
            Assert.Contains("Environments:lab:Targets:core-1:Community", warned, StringComparison.Ordinal);
            Assert.DoesNotContain("laid-over", warned + File.ReadAllText(copy), StringComparison.Ordinal);
        }
        finally { Ended(folder); }
    }

    /// <summary>The hashtable goes to JSON and comes back a context: its whole numbers are whole (beta PSX-004).</summary>
    [Fact]
    public void The_configuration_as_a_hashtable_goes_to_JSON_and_back()
    {
        (string file, string folder) = Followed(TwoTargets);
        try
        {
            Assert.Empty(Invoke($$"""
                Set-FathomEnvironment lab -Retries 1 -Context $ctx | Out-Null
                @{ Fathom = (Get-FathomConfiguration -AsHashtable -IncludeSecret -Context $ctx) } | ConvertTo-Json -Depth 20 | Set-Content '{{file}}.json'
                (New-FathomContext -Path '{{file}}.json').Dispose()
                """).Errors);
        }
        finally { Ended(folder); }
    }

    /// <summary>A scope is taken out with everything beneath it, however that is written (beta PSX-020).</summary>
    [Fact]
    public void Remove_FathomScope_takes_the_scopes_written_by_path_beneath_it()
    {
        (_, string folder) = Followed(
            "Fathom:\n  Environments:\n    lab:\n      Scopes:\n        dc-a: { Community: secret-a }\n        dc-a/rack-4: { Targets: { e1: { Address: 10.0.0.1 } } }\n        dc-ab: { Targets: { e2: { Address: 10.0.0.2 } } }\n");
        try
        {
            Assert.Empty(Invoke("Remove-FathomScope lab dc-a -Confirm:$false -Context $ctx").Errors);

            Assert.Equal(["dc-ab"], Invoke("(Get-FathomScope -Context $ctx).Path").Output.Select(path => path.ToString()));
            Assert.Equal(["e2"], Invoke("(Get-SnmpTarget -Context $ctx).Name").Output.Select(name => name.ToString()));
        }
        finally { Ended(folder); }
    }

    /// <summary>What a save would undo -- a file that no longer validates, a list both sides wrote -- is refused, and -Force writes it (beta PSX-002).</summary>
    [Theory]
    [InlineData("Set-FathomEnvironment lab -Retries 2 -Context $ctx", TwoTargets + "        hand: { Address: 10.0.0.9, Timeout: banana }\n", "banana")]
    [InlineData("Set-FathomEnvironment lab -Retries 2 -Context $ctx", "Fathom: [ {\n", "cannot be read")]
    [InlineData("Set-SnmpTarget core-1 -Retries 2 -Context $ctx", "Fathom:\n  Environments:\n    lab:\n      Targets:\n        core-1: { Address: 10.0.0.1, Retries: 5 }\n", "Environments:lab:Targets:core-1:Retries")]
    [InlineData("Add-SnmpUser a -Context $ctx", TwoTargets + "  Security:\n    Users:\n      - { Name: b }\n", "Security:Users:0:Name")]
    public void Save_refuses_to_undo_what_somebody_else_saved(string here, string there, string named)
    {
        (string file, string folder) = Followed(TwoTargets);
        try
        {
            Invoke(here);
            File.WriteAllText(file, there);

            ErrorRecord refused = Refused("Save-FathomContext -Context $ctx");

            Assert.StartsWith("ConfigurationChanged", refused.FullyQualifiedErrorId, StringComparison.Ordinal);
            Assert.Contains(named, refused.Exception.Message, StringComparison.Ordinal);
            Assert.Equal(there, File.ReadAllText(file));

            Assert.Empty(Invoke("Save-FathomContext -Force -Context $ctx").Errors);
            Assert.NotEqual(there, File.ReadAllText(file));
        }
        finally { Ended(folder); }
    }

    /// <summary>A configuration kept elsewhere and linked to is written where it is, and the link stays a link.</summary>
    [Fact]
    public void Save_writes_through_a_link()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a link needs elevation there");
        (string file, string folder) = Followed(TwoTargets);
        try
        {
            string link = Path.Combine(folder, "linked.yaml");
            File.CreateSymbolicLink(link, file);

            Assert.Empty(Invoke($"Set-FathomEnvironment lab -Retries 2 -Context $ctx; Save-FathomContext -Path '{link}' -Context $ctx").Errors);

            Assert.Equal(file, File.ResolveLinkTarget(link, returnFinalTarget: true)?.FullName);
            Assert.Contains("Retries: 2", File.ReadAllText(file), StringComparison.Ordinal);
        }
        finally { Ended(folder); }
    }

    /// <summary>A save that cannot be written leaves the file as it was, and nothing beside it (beta PSX-029).</summary>
    [Fact]
    public void A_save_that_fails_leaves_the_old_file_whole()
    {
        string folder = Directory.CreateTempSubdirectory("fathom-ps-").FullName;
        try
        {
            string taken = Directory.CreateDirectory(Path.Combine(folder, "fathom.yaml")).FullName;     // the rename cannot replace it

            ErrorRecord refused = Refused($"New-FathomContext | Set-FathomContext; Save-FathomContext -Path '{taken}'");

            Assert.StartsWith("ConfigurationNotWritten", refused.FullyQualifiedErrorId, StringComparison.Ordinal);
            Assert.Equal([taken], Directory.GetFileSystemEntries(folder));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    /// <summary>A word the tree could not follow is refused, and the session goes on as it was (beta PSX-019).</summary>
    [Theory]
    [InlineData("Add-SnmpTarget q4 10.0.0.4 -Environment lab -User nobody", "nobody")]
    [InlineData("Set-SnmpTarget core-1 -User ''", "''")]
    [InlineData("Set-FathomEnvironment lab -Variables noSuchObject", "noSuchObject")]
    [InlineData("Add-SnmpUser op; Set-SnmpTarget core-1 -User op; Remove-SnmpUser op -Confirm:$false", "op")]
    public void A_change_the_tree_could_not_follow_is_refused(string change, string named)
    {
        (_, string folder) = Followed(TwoTargets);
        try
        {
            ErrorRecord refused = Refused($"$PSDefaultParameterValues['*:Context'] = $ctx; {change}");

            Assert.StartsWith("ConfigurationRefused", refused.FullyQualifiedErrorId, StringComparison.Ordinal);
            Assert.Contains(named, refused.Exception.Message, StringComparison.Ordinal);
            Assert.Equal("10.0.0.7:161", Invoke("Set-SnmpTarget core-1 -Address 10.0.0.7 -Context $ctx | Out-Null; $ctx.Environments.Targets['core-1'].Target.EndPoint.ToString()").Output.Single().ToString());
        }
        finally { Ended(folder); }
    }

    /// <summary>What a noun cmdlet hands on, and the context, serialise without a credential at any depth (beta PSX-010).</summary>
    [Theory]
    [InlineData("Get-SnmpTarget c1")]
    [InlineData("Get-SnmpUser op")]
    [InlineData("Get-FathomContext")]
    public void An_exported_item_carries_no_credential(string item)
    {
        string text = string.Concat(Invoke($$"""
            New-FathomContext | Set-FathomContext
            Add-FathomEnvironment lab -Community ZZCOMMZZ | Out-Null
            Add-SnmpUser op -Auth HmacSha256 -AuthPassword (ConvertTo-SecureString 'ZZAUTHZZ1' -AsPlainText -Force) | Out-Null
            Add-SnmpTarget c1 127.0.0.1:1161 -Environment lab | Out-Null
            $item = {{item}}
            [System.Management.Automation.PSSerializer]::Serialize($item, 4)
            $item | ConvertTo-Json -Depth 5 -WarningAction SilentlyContinue
            """).Output);

        Assert.Contains("lab", text, StringComparison.Ordinal);
        Assert.DoesNotContain("ZZ", text, StringComparison.Ordinal);
    }

    /// <summary>A passphrase with no protocol to use it is refused, naming the word to add (beta PSA-006).</summary>
    [Theory]
    [InlineData("-AuthPassword $secret", "Auth is None")]
    [InlineData("-Auth HmacSha256 -AuthPassword $secret -PrivPassword $secret", "Priv is None")]
    public void A_passphrase_without_its_protocol_is_refused(string words, string said)
    {
        ErrorRecord refused = Refused($"New-FathomContext | Set-FathomContext; $secret = ConvertTo-SecureString 'long-enough' -AsPlainText -Force; Add-SnmpUser op {words}");

        Assert.Contains(said, refused.Exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("long-enough", refused.Exception.Message, StringComparison.Ordinal);
    }
}
