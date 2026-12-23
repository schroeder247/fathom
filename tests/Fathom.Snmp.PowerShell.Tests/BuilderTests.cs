// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.ObjectModel;
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using Fathom.Mibs;
using Fathom.Snmp;
using Xunit;

namespace Fathom.PowerShell.Tests;

/// <summary>
/// <b>The module writes the config a noun at a time.</b> Each section is added, changed and taken out by its own
/// cmdlets, targets come from anything with a name and an address, and what the devices say is read by cmdlets.
/// </summary>
public sealed class BuilderTests : IAsyncLifetime
{
    private static readonly byte[] ChassisA = [0xAA, 0, 0, 0, 0, 1];
    private static readonly byte[] ChassisB = [0xBB, 0, 0, 0, 0, 2];
    private ISnmpListener _core1 = null!;
    private ISnmpListener _core2 = null!;
    private Runspace _runspace = null!;

    public ValueTask InitializeAsync()
    {
        _core2 = Device("core-2", ChassisB, "Gi1/0/24", ChassisA, "Gi1/0/1", "core-1", null).Serve();
        _core1 = Device("core-1", ChassisA, "Gi1/0/1", ChassisB, "Gi1/0/24", "core-2", _core2.EndPoint.Address).Serve();
        InitialSessionState state = InitialSessionState.CreateDefault();
        state.ImportPSModule(Path.Combine(Path.GetDirectoryName(typeof(GetSnmpValueCommand).Assembly.Location)!, "Fathom.Snmp.psd1"));   // as Import-Module loads it: the manifest, with its types and format files
        _runspace = RunspaceFactory.CreateRunspace(state);
        _runspace.Open();
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        _runspace.Dispose();
        await _core1.DisposeAsync();
        await _core2.DisposeAsync();
    }

    // A switch as SNMPv2-MIB, IF-MIB, LLDP-MIB and IP-MIB describe it.
    private static SnmpVariableSet Device(string name, byte[] chassis, string portId, byte[] remoteChassis, string remotePortId, string remoteName, System.Net.IPAddress? remoteAddress)
    {
        SnmpVariableSet system = SnmpVariableSet.From(new SnmpV2Mib.SystemGroup { SysName = name, SysDescr = $"{name} switch", SysObjectID = Oid.Parse("1.3.6.1.4.1.8072.3.2.10"), SysUpTime = TimeSpan.FromMinutes(5) })
            .With(SnmpVariableSet.From([new SnmpV2Mib.SysOREntry { Index = Oid.Parse("1"), SysORID = IfMib.Module.Identity!.Value, SysORDescr = "IF-MIB", SysORUpTime = TimeSpan.Zero },
                                        new SnmpV2Mib.SysOREntry { Index = Oid.Parse("2"), SysORID = LldpMib.Module.Identity!.Value, SysORDescr = "LLDP-MIB", SysORUpTime = TimeSpan.Zero },
                                        new SnmpV2Mib.SysOREntry { Index = Oid.Parse("3"), SysORID = IpMib.Module.Identity!.Value, SysORDescr = "IP-MIB", SysORUpTime = TimeSpan.Zero }]));
        SnmpVariableSet ports = SnmpVariableSet.From([new IfMib.IfEntry { Index = Oid.Parse("1"), IfIndex = 1, IfDescr = portId, IfOperStatus = IfMib.IfOperStatusValue.Up, IfInOctets = new Counter32(500) }]);
        SnmpVariableSet lldp = SnmpVariableSet.From(
        [
            new Varbind(LldpMib.LldpLocChassisIdSubtype.Instance.ToOid(), SnmpValue.Integer((long)LldpMib.LldpChassisIdSubtype.MacAddress)),
            new Varbind(LldpMib.LldpLocChassisId.Instance.ToOid(), SnmpValue.OctetString(chassis)),
        ]).With(SnmpVariableSet.From([new LldpMib.LldpLocPortEntry { Index = Oid.Parse("1"), LldpLocPortIdSubtype = LldpMib.LldpPortIdSubtype.InterfaceName, LldpLocPortId = System.Text.Encoding.ASCII.GetBytes(portId), LldpLocPortDesc = "uplink" }]))
          .With(SnmpVariableSet.From([new LldpMib.LldpRemEntry { Index = Oid.Parse("0.1.1"), LldpRemChassisIdSubtype = LldpMib.LldpChassisIdSubtype.MacAddress, LldpRemChassisId = remoteChassis, LldpRemPortIdSubtype = LldpMib.LldpPortIdSubtype.InterfaceName, LldpRemPortId = System.Text.Encoding.ASCII.GetBytes(remotePortId), LldpRemSysName = remoteName }]));
        SnmpVariableSet managed = remoteAddress is null ? SnmpVariableSet.Empty() : SnmpVariableSet.From([new LldpMib.LldpRemManAddrEntry { Index = Oid.Parse($"0.1.1.1.4.{remoteAddress}"), LldpRemManAddrIfSubtype = LldpMib.LldpManAddrIfSubtype.IfIndex, LldpRemManAddrIfId = 1 }]);
        // The neighbour cache: 10.40.0.9 at AA-BB-CC-DD-EE-09 on interface 1.
        SnmpVariableSet arp = SnmpVariableSet.From([new IpMib.IpNetToPhysicalEntry { Index = Oid.Parse("1.1.4.10.40.0.9"), IpNetToPhysicalPhysAddress = System.Net.NetworkInformation.PhysicalAddress.Parse("AA-BB-CC-DD-EE-09"), IpNetToPhysicalType = IpMib.IpNetToPhysicalTypeValue.Dynamic, IpNetToPhysicalState = IpMib.IpNetToPhysicalStateValue.Reachable }]);
        return system.With(ports).With(lldp).With(managed).With(arp);
    }

    private Collection<PSObject> Run(string script)
    {
        using var shell = System.Management.Automation.PowerShell.Create();
        shell.Runspace = _runspace;
        shell.AddScript(script);
        Collection<PSObject> results = shell.Invoke();
        Assert.False(shell.HadErrors, string.Join("; ", shell.Streams.Error.Select(e => e.ToString())));
        return results;
    }

    // The config's configuration with its credentials: the view a reader sees withholds them, and reads back as what it views.
    private static FathomConfig WithSecrets(Collection<PSObject> results)
        => FathomConfig.Bind((System.Collections.IDictionary)FathomConfig.ToDictionary((FathomConfig)Assert.Single(results).BaseObject));

    private static string Text(PSObject item, string property) => item.Properties[property].Value?.ToString() ?? "";

    private string Plan => $$"""
        New-FathomConfig | Set-FathomConfig
        Add-FathomPolicy lldp-capable -When 'Implements("LLDP-MIB")' -Effect Append -Add @{ Tags = @{ lldp = 'yes' } } | Out-Null
        Add-FathomSink audit log -Where 'Object.Name == "sysName.0"' -Settings @{ Level = 'Warning' } | Out-Null
        Add-FathomEnvironment lab -Community public -Timeout 3s -Policies lldp-capable | Out-Null
        Add-FathomScope lab hq -Interval 10s -Variables sysName.0, sysUpTime.0, ifTable | Out-Null
        Add-FathomWatch system -Where 'Object.Name.StartsWith("sys")' -Sinks audit | Out-Null
        Add-FathomWatch ports -Rules @{ When = 'Object.Name == "ifOperStatus" && Value.ToInt64() == 2'; Level = 'Warning'; Message = 'port is down' } | Out-Null
        @(
            [pscustomobject]@{ hostname = 'core-1'; primary_ip4 = '{{_core1.EndPoint}}/24'; role = 'core' },
            [pscustomobject]@{ hostname = 'core-2'; primary_ip4 = '{{_core2.EndPoint}}'; role = 'core' }
        ) | Add-SnmpTarget -Environment lab -Scope hq -Tags @{ role = 'core' } | Out-Null
        $config = (Get-FathomConfig).Options
        """;

    /// <summary>The config is written a noun at a time, targets come from an API's own records, and the configuration is what the fluent chain would have made.</summary>
    [Fact]
    public void The_module_writes_the_config_a_noun_at_a_time()
    {
        Run(Plan);
        var built = (FathomConfig)Run("$config").Single().BaseObject;

        Assert.Equal(TimeSpan.FromSeconds(3), built.Environments["lab"].Timeout);
        Assert.Equal(TimeSpan.FromSeconds(10), built.Environments["lab"].Scopes["hq"].Interval);
        Assert.Equal(["core-1", "core-2"], built.Environments["lab"].Scopes["hq"].Targets.Keys);
        Assert.Equal(_core1.EndPoint.ToString(), built.Environments["lab"].Scopes["hq"].Targets.Values.First().Address);   // the prefix length an API adds is dropped
        Assert.Equal("core", built.Environments["lab"].Scopes["hq"].Targets.Values.First().Tags["role"]);
        Assert.Equal(["sysName.0", "sysUpTime.0", "ifTable"], built.Environments["lab"].Scopes["hq"].Variables.Select(v => v.Objects[0]));
        Assert.Equal(["audit"], built.Watches["system"].Sinks);
        Assert.Equal("port is down", Assert.Single(built.Watches["ports"].Rules).Message);
        Assert.Equal(FathomPolicyEffect.Append, built.Policies["lldp-capable"].Effect);
        Assert.Equal("yes", built.Policies["lldp-capable"].Add!.Tags["lldp"]);
        Assert.Equal("Warning", built.Sinks["audit"].Settings["Level"]);
    }

    /// <summary>
    /// <b>A variable is an object's name, or a hashtable of its own keys</b>: a name is a variable of that object named
    /// after it; a hashtable says its name, objects and cadence as the file's <c>Variables:</c> entry does.
    /// </summary>
    [Fact]
    public void A_variable_is_a_name_or_a_hashtable_of_its_keys()
    {
        var built = (FathomConfig)Run("""
            New-FathomConfig | Set-FathomConfig
            Add-FathomEnvironment lab -Variables sysUpTime.0, @{ Name = 'cpu'; Objects = 'hrProcessorLoad'; Interval = '00:00:30' } | Out-Null
            Add-FathomPolicy deep -Effect Append -Add @{ Variables = @{ Name = 'neighbours'; Objects = 'lldpRemTable', 'lldpLocPortTable' } } | Out-Null
            (Get-FathomConfig).Options
            """).Single().BaseObject;

        IList<SnmpVariableOptions> variables = built.Environments["lab"].Variables;
        Assert.Equal(["sysUpTime.0", "cpu"], variables.Select(v => v.Name));
        Assert.Equal(["hrProcessorLoad"], variables[1].Objects);
        Assert.Equal(TimeSpan.FromSeconds(30), variables[1].Interval);
        SnmpVariableOptions neighbours = Assert.Single(built.Policies["deep"].Add!.Variables);
        Assert.Equal(("neighbours", 2), (neighbours.Name, neighbours.Objects.Count));
    }

    /// <summary>A hashtable key a variable does not have is refused by its name, as the file's binder refuses it.</summary>
    [Fact]
    public void A_variable_key_it_does_not_have_is_refused_by_its_name()
    {
        using var shell = System.Management.Automation.PowerShell.Create();
        shell.Runspace = _runspace;
        shell.AddScript("New-FathomConfig | Set-FathomConfig; Add-FathomEnvironment lab -Variables @{ Objcets = 'sysUpTime' }");
        shell.Invoke();

        Assert.True(shell.HadErrors);
        Assert.Contains("Objcets", string.Join("; ", shell.Streams.Error.Select(e => e.ToString())), StringComparison.Ordinal);
    }

    /// <summary>
    /// A Modify policy's <c>-Set</c> takes every word the configuration's policy <c>Set</c> does: the walk's page
    /// size and the breaker's section too, not only the reach and cadence words.
    /// </summary>
    [Fact]
    public void A_policy_sets_the_page_size_and_the_breaker_as_the_configuration_does()
    {
        var built = (FathomConfig)Run("""
            New-FathomConfig | Set-FathomConfig
            Add-FathomPolicy slow-agents -When 'Tag("role") == "edge"' -Set @{
                MaxRepetitions = 10
                Breaker = @{ FailureRatio = 0.25; MinimumThroughput = 20; SamplingDuration = '1m'; BreakDuration = '15s' }
            } | Out-Null
            (Get-FathomConfig).Options
            """).Single().BaseObject;

        FathomPolicySetOptions set = built.Policies["slow-agents"].Set!;
        Assert.Equal(10, set.MaxRepetitions);
        Assert.Equal(0.25, set.Breaker!.FailureRatio);
        Assert.Equal(20, set.Breaker.MinimumThroughput);
        Assert.Equal(TimeSpan.FromMinutes(1), set.Breaker.SamplingDuration);
        Assert.Equal(TimeSpan.FromSeconds(15), set.Breaker.BreakDuration);
    }

    /// <summary>
    /// The configuration round-trips through a file in either spelling, and the built object sets the config.
    /// <c>-IncludeSecret</c> because a round trip is exactly the case that needs the credentials: without it
    /// the file says <c>***</c>, which is the point of the rule below.
    /// </summary>
    [Fact]
    public void The_configuration_is_a_file_in_either_spelling_and_sets_the_config()
    {
        string folder = Directory.CreateTempSubdirectory("fathom-ps-").FullName;
        try
        {
            Run(Plan);
            Run($"$config | Export-FathomConfig '{Path.Combine(folder, "fathom.yaml")}' -IncludeSecret; $config | Export-FathomConfig '{Path.Combine(folder, "fathom.json")}' -IncludeSecret");
            var yaml = (FathomConfig)Run($"(New-FathomConfig -Path '{Path.Combine(folder, "fathom.yaml")}').Options").Single().BaseObject;
            var json = (FathomConfig)Run($"(New-FathomConfig -Path '{Path.Combine(folder, "fathom.json")}').Options").Single().BaseObject;
            Assert.Equal(FathomConfig.ToJson(yaml), FathomConfig.ToJson(json));
            Assert.Equal(["core-1", "core-2"], yaml.Environments["lab"].Scopes["hq"].Targets.Keys);

            Assert.Equal("core-1", Text(Run("Get-SnmpValue core-1 sysName.0").Single(), "Value"));
            Assert.Equal("core-2", Text(Run("Get-SnmpValue core-2 sysName.0").Single(), "Value"));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>
    /// <b>C1, at the door the September 2026 review named and the first fix left open.</b> A configuration written to a file
    /// carries no credential unless the writer asked for one — a file is committed, pasted into tickets and
    /// attached to email, so the safe form is what composes and the working form is named.
    /// </summary>
    /// <remarks>
    /// Stated over both spellings, because the YAML and JSON writers are two serialisers over one dictionary
    /// and only the dictionary is shared: a redaction applied in one of them would leave the other leaking.
    /// The <c>-IncludeSecret</c> half is the control — without it the rule would also pass against a cmdlet
    /// that had simply stopped writing communities at all.
    /// </remarks>
    [Theory]
    [InlineData("fathom.yaml")]
    [InlineData("fathom.json")]
    public void A_configuration_written_to_a_file_redacts_its_credentials_unless_asked(string name)
    {
        string folder = Directory.CreateTempSubdirectory("fathom-ps-").FullName;
        try
        {
            string path = Path.Combine(folder, name);
            Run(Plan);

            Run($"$config | Export-FathomConfig '{path}'");
            string redacted = File.ReadAllText(path);
            Assert.DoesNotContain("public", redacted, StringComparison.Ordinal);
            Assert.Contains("***", redacted, StringComparison.Ordinal);

            Run($"$config | Export-FathomConfig '{path}' -IncludeSecret");
            Assert.Contains("public", File.ReadAllText(path), StringComparison.Ordinal);   // the control: it can still write one
            if (!OperatingSystem.IsWindows())
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));   // credentials are the owner's alone
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>
    /// <b>One noun for the config.</b> <c>Get-FathomConfig</c> is the live one, and what it returns goes to
    /// <c>Export-FathomConfig</c> as its <c>Options</c> do: the words are the same words.
    /// </summary>
    [Fact]
    public void The_live_config_exports_as_its_options_do()
    {
        string folder = Directory.CreateTempSubdirectory("fathom-ps-").FullName;
        try
        {
            string live = Path.Combine(folder, "live.yaml"), words = Path.Combine(folder, "words.yaml");
            Run(Plan);
            Assert.IsType<FathomHost>(Run("Get-FathomConfig").Single().BaseObject);
            Run($"Get-FathomConfig | Export-FathomConfig '{live}'; (Get-FathomConfig).Options | Export-FathomConfig '{words}'");
            Assert.Contains("core-1", File.ReadAllText(live), StringComparison.Ordinal);
            Assert.Equal(File.ReadAllText(words), File.ReadAllText(live));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>
    /// <c>Test-FathomConfig</c> answers true or false, says why with the id <c>Set-FathomConfig</c> would give, and leaves
    /// the session's config as it was: a script asks before it sets.
    /// </summary>
    [Theory]
    [InlineData("Fathom:\n  Environments:\n    lab:\n      Targets:\n        other: { Address: 127.0.0.1 }\n", true, "")]
    [InlineData("Fathom:\n  Environments:\n    lab:\n      Targts: {}\n", false, "ConfigRefused")]
    [InlineData("Fathom:\n  Sinks:\n    history: { Kind: stroe }\n  Environments:\n    lab:\n      Community: public\n      Variables:\n        - { Name: p, Objects: [ifOperStatus], Interval: 00:00:30 }\n      Targets:\n        other: { Address: 127.0.0.1 }\n", false, "ConfigRefused")]
    [InlineData("Fathom: [\n", false, "ConfigNotReadable")]
    [InlineData(null, false, "PathNotFound")]
    public void A_file_is_tested_without_becoming_the_config(string? yaml, bool holds, string id)
    {
        string folder = Directory.CreateTempSubdirectory("fathom-ps-").FullName;
        try
        {
            string path = Path.Combine(folder, "fathom.yaml");
            if (yaml is not null) File.WriteAllText(path, yaml);
            Run(Plan);
            object before = Run("Get-FathomConfig").Single().BaseObject;

            using var shell = System.Management.Automation.PowerShell.Create();
            shell.Runspace = _runspace;
            Assert.Equal(holds, Assert.Single(shell.AddCommand("Test-FathomConfig").AddArgument(path).Invoke()).BaseObject);
            Assert.Equal(id, string.Join(' ', shell.Streams.Error.Select(error => error.FullyQualifiedErrorId.Split(',')[0])));
            Assert.Same(before, Run("Get-FathomConfig").Single().BaseObject);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>
    /// An export says what it will do and keeps what it is told to keep: <c>-WhatIf</c> writes nothing, and
    /// <c>-NoClobber</c> refuses a file that is there, as <c>Export-Csv</c>'s do. It replaced a file without a word.
    /// </summary>
    [Fact]
    public void An_export_asks_before_replacing_what_it_is_told_to_keep()
    {
        string folder = Directory.CreateTempSubdirectory("fathom-ps-").FullName;
        try
        {
            string path = Path.Combine(folder, "fathom.yaml");
            Run(Plan);

            Run($"$config | Export-FathomConfig '{path}' -WhatIf");
            Assert.False(File.Exists(path));

            File.WriteAllText(path, "kept");
            Exception refused = Assert.ThrowsAny<Exception>(() => Run($"$config | Export-FathomConfig '{path}' -NoClobber"));
            Assert.Contains("-NoClobber", refused.Message, StringComparison.Ordinal);
            Assert.Equal("kept", File.ReadAllText(path));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>
    /// <b>A hashtable is a view of the configuration.</b> <c>Get-FathomConfig -AsHashtable</c> is the configuration
    /// as PowerShell holds a tree, its secrets withheld unless asked for, as an export's are; written back through the
    /// config, or through <c>ConvertTo-Json</c> and <c>ConvertFrom-Json -AsHashtable</c>, it is the same configuration.
    /// </summary>
    [Fact]
    public void The_configuration_is_a_hashtable_both_ways()
    {
        Run(Plan);
        string before = FathomConfig.ToJson((FathomConfig)Run("(Get-FathomConfig).Options").Single().BaseObject);

        object shape = Run("Get-FathomConfig -AsHashtable").Single().BaseObject;
        Assert.IsType<System.Collections.Specialized.OrderedDictionary>(shape);
        Assert.Equal("***", Run("(Get-FathomConfig -AsHashtable).Environments.lab.Community").Single().BaseObject);

        Run("$own = Get-FathomConfig -AsHashtable -IncludeSecret; (New-FathomConfig | Set-FathomConfig -PassThru).Set($own)");
        Assert.Equal(before, FathomConfig.ToJson((FathomConfig)Run("(Get-FathomConfig).Options").Single().BaseObject));

        Run("$own = Get-FathomConfig -AsHashtable -IncludeSecret | ConvertTo-Json -Depth 32 | ConvertFrom-Json -AsHashtable; (New-FathomConfig | Set-FathomConfig -PassThru).Set($own)");
        Assert.Equal(before, FathomConfig.ToJson((FathomConfig)Run("(Get-FathomConfig).Options").Single().BaseObject));
        Assert.Equal("public", Run("(Get-FathomConfig -AsHashtable -IncludeSecret).Environments.lab.Community").Single().BaseObject);
    }


    /// <summary>
    /// <b>A noun writes the config it is given</b>, and leaves the session's alone: <c>-Context</c> takes one
    /// <c>New-FathomConfig</c> made, and the item handed back carries it, so the next verb binds it by name.
    /// </summary>
    [Fact]
    public void A_noun_writes_the_config_it_is_given()
    {
        var results = Run("""
            New-FathomConfig | Set-FathomConfig
            $side = New-FathomConfig
            Add-FathomEnvironment lab -Community public -Config $side | Out-Null
            Get-FathomEnvironment -Config $side | Add-SnmpTarget core-1 10.0.0.1 -Environment lab | Out-Null
            @($side.Options.Environments['lab'].Targets.Keys).Count
            @((Get-FathomConfig).Options.Environments.Keys).Count
            (Get-SnmpTarget -Config $side).Name
            """);
        Assert.Equal(["1", "0", "core-1"], results.Select(item => item.ToString()));
    }

    /// <summary>
    /// <b>Add puts in, Set changes, Remove takes out</b>: Add refuses a name the config has, Set one it has not, and
    /// what Set leaves unsaid stays as it was.
    /// </summary>
    [Fact]
    public void Add_puts_in_Set_changes_and_Remove_takes_out()
    {
        Run("""
            New-FathomConfig | Set-FathomConfig
            Add-FathomEnvironment lab -Community public -Timeout 3s | Out-Null
            Add-FathomScope lab dc-a/rack-4 -Interval 30s | Out-Null
            Add-SnmpTarget core-1 -Environment lab -Scope dc-a/rack-4 -Tags role=core | Out-Null
            Set-FathomEnvironment lab -Timeout 5s | Out-Null
            Set-SnmpTarget core-1 -Address 10.0.0.9 | Out-Null
            """);
        var built = (FathomConfig)Run("(Get-FathomConfig).Options").Single().BaseObject;
        Assert.Equal(TimeSpan.FromSeconds(5), built.Environments["lab"].Timeout);
        Assert.Equal("***", built.Environments["lab"].Community);                             // left as it was; a view withholds it
        SnmpTargetOptions target = built.Environments["lab"].Scopes["dc-a"].Scopes["rack-4"].Targets["core-1"];
        Assert.Equal(("10.0.0.9", "core"), (target.Address, target.Tags["role"]));
        Assert.Equal(["dc-a", "dc-a/rack-4"], Run("(Get-FathomScope lab).Path").Select(item => item.ToString()));

        using (var shell = System.Management.Automation.PowerShell.Create())
        {
            shell.Runspace = _runspace;
            shell.AddScript("Add-FathomEnvironment lab; Set-FathomWatch nothing -Where 'true'").Invoke();
            Assert.Equal(["AlreadyExists", "NotFound"], shell.Streams.Error.Select(error => error.FullyQualifiedErrorId.Split(',')[0]));
        }

        Run("Get-SnmpTarget core-1 | Set-SnmpTarget -Timeout 2s | Out-Null");                  // a piped item carries no credential to write back
        FathomConfig said = WithSecrets(Run("(Get-FathomConfig).Options"));
        Assert.Equal(("public", null), (said.Environments["lab"].Community, said.Environments["lab"].Scopes["dc-a"].Scopes["rack-4"].Targets["core-1"].Community));
        Run("Get-SnmpTarget core-* | Remove-SnmpTarget -Confirm:$false; Remove-FathomScope lab dc-a -Confirm:$false");
        built = (FathomConfig)Run("(Get-FathomConfig).Options").Single().BaseObject;
        Assert.Empty(built.Environments["lab"].Scopes);
        Run("Remove-FathomEnvironment lab -Confirm:$false");
        Assert.Empty(((FathomConfig)Run("(Get-FathomConfig).Options").Single().BaseObject).Environments);
    }

    /// <summary>
    /// <b>What is in force at a device says where it came from.</b> A variable on the environment and one on a target, and a
    /// policy whose condition picks one device, each listed at the device with the level that assigned it.
    /// </summary>
    [Fact]
    public void Get_FathomAssignment_says_what_each_device_pulls_and_where_it_was_assigned()
    {
        var results = Run("""
            New-FathomConfig | Set-FathomConfig
            Add-FathomPolicy -Name slow -When 'Name == "core-2"' -Set @{ Timeout = '1s' } | Out-Null
            Add-FathomEnvironment lab -Community public -Variables sysUpTime -Policies slow | Out-Null
            Add-SnmpTarget core-1 10.0.0.1 -Environment lab -Variables ifTable | Out-Null
            Add-SnmpTarget core-2 10.0.0.2 -Environment lab | Out-Null
            Get-FathomAssignment | ForEach-Object { "$($_.Target) $($_.Kind) $($_.Name) $($_.AssignedAt)" }
            """).Select(item => item.ToString()).ToList();

        Assert.Contains("core-1 Variable sysUpTime environment lab", results);
        Assert.Contains("core-1 Variable ifTable target row", results);
        Assert.Contains("core-2 Policy slow environment lab", results);
        Assert.DoesNotContain(results, line => line.StartsWith("core-1 Policy", StringComparison.Ordinal));
        Assert.DoesNotContain(results, line => line.StartsWith("core-2 Variable ifTable", StringComparison.Ordinal));

        Assert.Equal(["core-2 slow"], Run("Get-FathomAssignment core-* -Kind Policy | ForEach-Object { \"$($_.Target) $($_.Name)\" }").Select(item => item.ToString()));
    }

    /// <summary>Removing a policy takes it out of every level that assigns it, so what is left still validates.</summary>
    [Fact]
    public void Removing_a_policy_unassigns_it_everywhere()
    {
        var built = (FathomConfig)Run("""
            New-FathomConfig | Set-FathomConfig
            Add-FathomPolicy quiet -Effect Modify -Set @{ Interval = '5m' } | Out-Null
            Add-FathomEnvironment lab -Policies quiet | Out-Null
            Add-SnmpTarget core-1 -Environment lab -Policies quiet | Out-Null
            Remove-FathomPolicy quiet -Confirm:$false
            (Get-FathomConfig).Options
            """).Single().BaseObject;
        Assert.Empty(built.Policies);
        Assert.Empty(built.Environments["lab"].Policies);
        Assert.Empty(built.Environments["lab"].Targets["core-1"].Policies);
    }

    /// <summary>
    /// <b>The session's configuration, in every format .NET reads.</b> With no <c>-Configuration</c>, the export is the
    /// session's own; YAML, JSON and INI by extension and a key-per-file directory by <c>-Format</c> each read back as
    /// the same configuration.
    /// </summary>
    [Theory]
    [InlineData("fathom.yaml", "")]
    [InlineData("fathom.json", "")]
    [InlineData("fathom.ini", "")]
    [InlineData("secrets", "-Format KeyPerFile")]
    public void The_sessions_configuration_exports_in_every_format_and_reads_back(string name, string format)
    {
        string folder = Directory.CreateTempSubdirectory("fathom-ps-").FullName;
        try
        {
            string path = Path.Combine(folder, name);
            Run(Plan);
            string session = FathomConfig.ToJson((FathomConfig)Run("(Get-FathomConfig).Options").Single().BaseObject);

            Run($"Export-FathomConfig -Path '{path}' {format} -IncludeSecret");
            var read = (FathomConfig)Run($"(New-FathomConfig -Path '{path}').Options").Single().BaseObject;

            Assert.Equal(session, FathomConfig.ToJson(read));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>
    /// An environment file is the configuration as <c>docker run --env-file</c> and systemd's <c>EnvironmentFile</c> take
    /// it — <c>Fathom__…=value</c>, the keys a host's environment-variable provider reads — redacted unless asked.
    /// </summary>
    [Fact]
    public void An_environment_file_is_the_configuration_as_variables()
    {
        string folder = Directory.CreateTempSubdirectory("fathom-ps-").FullName;
        try
        {
            string path = Path.Combine(folder, "fathom.env");
            Run(Plan);
            Run($"$config | Export-FathomConfig -Path '{path}'");
            string[] lines = File.ReadAllLines(path);

            Assert.Contains("Fathom__Environments__lab__Community=***", lines);
            Assert.Contains($"Fathom__Environments__lab__Scopes__hq__Targets__core-1__Address={_core1.EndPoint}", lines);   // keyed by its name
            Assert.All(lines, line => Assert.Matches("^Fathom__[^=]+=", line));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>
    /// A file read by the shell is layered as a host layers it: a <c>Fathom__…</c> environment variable says a key over
    /// the file, and the effective configuration names it as the source.
    /// </summary>
    [Fact]
    public void An_environment_variable_lays_a_key_over_the_file()
    {
        string folder = Directory.CreateTempSubdirectory("fathom-ps-").FullName;
        try
        {
            string path = Path.Combine(folder, "fathom.yaml");
            Run(Plan);
            Run($"$config | Export-FathomConfig -Path '{path}' -IncludeSecret");
            Environment.SetEnvironmentVariable("Fathom__Environments__lab__Timeout", "00:00:07");
            Run($"Set-FathomConfig -Path '{path}'");

            PSObject timeout = Run("Get-FathomConfig -Effective | Where-Object Key -eq 'Environments:lab:Timeout'").Single();
            Assert.Equal(("00:00:07", "environment variables"), (Text(timeout, "Value"), Text(timeout, "Source")));
        }
        finally
        {
            Environment.SetEnvironmentVariable("Fathom__Environments__lab__Timeout", null);
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>
    /// A session sets its config from a file as often as it likes. Each config ends the configuration it was read from,
    /// whose watcher -- an inotify instance on Linux, where a user has 128 -- would otherwise outlive it, until a set
    /// failed with "the configured user limit (128) on the number of inotify instances has been reached".
    /// </summary>
    [Fact]
    public void A_session_sets_its_config_from_a_file_more_often_than_linux_has_watchers()
    {
        string folder = Directory.CreateTempSubdirectory("fathom-ps-").FullName;
        try
        {
            string path = Path.Combine(folder, "fathom.yaml");
            File.WriteAllText(path, "Fathom:\n  Environments:\n    lab:\n      Variables:\n        - Objects: [ sysName ]\n");
            Run($"1..150 | ForEach-Object {{ Set-FathomConfig -Path '{path}' }}");

            PSObject objects = Run("Get-FathomConfig -Effective | Where-Object Key -eq 'Environments:lab:Variables:0:Objects:0'").Single();
            Assert.Equal(("sysName", $"file {path}"), (Text(objects, "Value"), Text(objects, "Source")));
        }
        finally
        {
            Run("New-FathomConfig | Set-FathomConfig");
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>
    /// A configuration with an <c>Agents</c> section exports redacted (M10): its per-network communities are a map of
    /// secrets, which the redaction used to replace with one string and then fail to write as a map.
    /// </summary>
    [Fact]
    public void A_configuration_with_agents_exports_redacted()
    {
        string folder = Directory.CreateTempSubdirectory("fathom-ps-").FullName;
        try
        {
            string path = Path.Combine(folder, "agents.yaml");
            Run("(New-FathomConfig | Set-FathomConfig -PassThru).Set(@{ Agents = @{ lab = @{ Bind = '127.0.0.1:16161'; Community = 'agent-secret'; Communities = @{ '10.0.0.0/8' = 'net-secret' } } } })");

            Run($"Export-FathomConfig '{path}'");

            string redacted = File.ReadAllText(path);
            Assert.DoesNotContain("secret", redacted, StringComparison.Ordinal);
            Assert.Contains("10.0.0.0/8", redacted, StringComparison.Ordinal);                // the network is kept; its community is withheld
            Assert.Contains("***", redacted, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>Identity, neighbours, links and the ARP cache are cmdlets; identifying the tree lets the policy select on what a device said.</summary>
    [Fact]
    public void The_module_explores_what_the_devices_say()
    {
        Run(Plan);

        Collection<PSObject> identities = Run("Get-SnmpIdentity");
        Assert.Equal(2, identities.Count);
        Assert.Contains("LLDP-MIB", (string[])identities[0].Properties["Modules"].Value);
        Assert.Equal("yes", Run("(Get-FathomConfig).Environments.Targets['core-1'].Target.Tags['lldp']").Single().BaseObject.ToString());   // recomposed: the policy selected on what it said

        PSObject neighbor = Run("Get-SnmpNeighbor core-1").Single();
        Assert.Equal("core-2", Text(neighbor, "SystemName"));
        Assert.Equal("Gi1/0/24", Text(neighbor, "PortId"));

        PSObject link = Run("Get-SnmpLink lab").Single();
        Assert.Equal("core-1:Gi1/0/1 <-> core-2:Gi1/0/24", link.BaseObject.ToString());

        PSObject arp = Run("Get-SnmpArpEntry core-1").Single();
        Assert.Equal("10.40.0.9", Text(arp, "Address"));
        Assert.Equal("AABBCCDDEE09", Text(arp, "PhysicalAddress"));
    }

    /// <summary>
    /// A device that never followed RFC 4293 keeps its neighbours in <c>ipNetToMediaTable</c> alone, and read as a device
    /// with none. A switch's address table says which VLAN and which address, not the arcs they are spelled in.
    /// </summary>
    [Fact]
    public async Task An_older_switch_says_its_neighbours_and_addresses()
    {
        await using ISnmpListener older = SnmpVariableSet.From([new IpMib.IpNetToMediaEntry { Index = Oid.Parse("3.10.40.0.9"), IpNetToMediaPhysAddress = System.Net.NetworkInformation.PhysicalAddress.Parse("AA-BB-CC-DD-EE-09"), IpNetToMediaType = IpMib.IpNetToMediaTypeValue.Dynamic }])
            .With(SnmpVariableSet.From([new Varbind(Oid.Parse("1.3.6.1.2.1.17.7.1.2.2.1.2.20.170.187.204.221.238.9"), SnmpValue.Integer(7))])).Serve();
        string at = $"127.0.0.1:{older.EndPoint.Port}";

        PSObject arp = Run($"Get-SnmpArpEntry {at}").Single();
        PSObject learned = Run($"Get-SnmpTable {at} dot1qTpFdbTable").Single();

        Assert.Equal(("3", "10.40.0.9", "AABBCCDDEE09", "Dynamic"), (Text(arp, "Interface"), Text(arp, "Address"), Text(arp, "PhysicalAddress"), Text(arp, "Type")));
        Assert.Null(arp.Properties["State"].Value);
        Assert.Equal(("20", "AA:BB:CC:DD:EE:09", "7"), (Text(learned, "dot1qFdbId"), Text(learned, "dot1qTpFdbAddress"), Text(learned, "dot1qTpFdbPort")));
        var shown = (PSPropertySet)((PSMemberSet)learned.Members["PSStandardMembers"]).Members["DefaultDisplayPropertySet"];
        Assert.Equal(["Target", "dot1qFdbId", "dot1qTpFdbAddress", "dot1qTpFdbPort"], shown.ReferencedPropertyNames);
    }

    /// <summary>A machine is found by its address through ARP and by its MAC on a switch, and an entry of the ARP cache pipes in.</summary>
    [Fact]
    public async Task Find_SnmpMachine_says_the_switch_and_the_port()
    {
        await using ISnmpListener device = SnmpVariableSet.From(
        [
            new Varbind(Oid.Parse("1.3.6.1.2.1.17.4.3.1.2.170.187.204.221.238.9"), SnmpValue.Integer(7)),
            new Varbind(Oid.Parse("1.3.6.1.2.1.31.1.1.1.1.7"), SnmpValue.OctetString("Gi1/0/7"u8.ToArray())),
            new Varbind(Oid.Parse("1.3.6.1.2.1.4.22.1.2.3.10.40.0.9"), SnmpValue.OctetString((byte[])[0xAA, 0xBB, 0xCC, 0xDD, 0xEE, 9])),
        ]).Serve();
        Run($"New-FathomConfig | Set-FathomConfig; Add-SnmpTarget -Name sw-1 -Address 127.0.0.1:{device.EndPoint.Port} -Environment campus | Out-Null");

        Assert.Equal(("sw-1", "Gi1/0/7"), (Text(Run("Find-SnmpMachine 10.40.0.9").Single(), "Target"), Text(Run("Find-SnmpMachine aabb.ccdd.ee09 campus").Single(), "Port")));
        Assert.Equal("Gi1/0/7", Text(Run("Get-SnmpArpEntry sw-1 | Find-SnmpMachine").Single(), "Port"));
        Assert.Matches(@"sw-1\s+Gi1/0/7\s+AA:BB:CC:DD:EE:09", string.Concat(Run("Find-SnmpMachine 10.40.0.9 | Out-String -Width 200")));

        using var shell = System.Management.Automation.PowerShell.Create();
        shell.Runspace = _runspace;
        Assert.Empty(shell.AddScript("Find-SnmpMachine 10.40.0.10").Invoke());
        Assert.Contains("in no ARP table", Assert.Single(shell.Streams.Error).ToString(), StringComparison.Ordinal);
    }

    /// <summary>A device's ports are one list, filtered by what is wrong with them, and shown as a person reads a port.</summary>
    [Fact]
    public async Task Get_SnmpPort_lists_the_ports_and_the_ones_that_are_down_or_losing_packets()
    {
        static IfMib.IfEntry Port(uint index, IfMib.IfOperStatusValue status, uint errors) => new()
        {
            Index = [index],
            IfIndex = (int)index,
            IfDescr = $"Gi1/0/{index}",
            IfSpeed = 1_000_000_000,
            IfAdminStatus = IfMib.IfAdminStatusValue.Up,
            IfOperStatus = status,
            IfLastChange = TimeSpan.FromHours(20),
            IfInErrors = new Counter32(errors),
            IfInOctets = new Counter32(1_000),
        };
        await using ISnmpListener device = SnmpVariableSet.From([new Varbind(SnmpNotifications.SysUpTime0, SnmpValue.TimeTicks(24 * 360_000))])
            .With(SnmpVariableSet.From([Port(1, IfMib.IfOperStatusValue.Up, 0), Port(2, IfMib.IfOperStatusValue.Down, 0), Port(3, IfMib.IfOperStatusValue.Up, 9)])).Serve();
        string at = $"127.0.0.1:{device.EndPoint.Port}";

        Assert.Equal(["Gi1/0/1", "Gi1/0/2", "Gi1/0/3"], Run($"Get-SnmpPort {at}").Select(port => Text(port, "Name")));
        Assert.Equal("Gi1/0/2", Text(Run($"Get-SnmpPort {at} -Down").Single(), "Name"));
        Assert.Equal("Gi1/0/3", Text(Run($"Get-SnmpPort {at} -Errors").Single(), "Name"));
        Assert.Equal("0", Text(Run($"Get-SnmpPort {at} -Over 100ms")[0], "Utilization"));
        Assert.Empty(Run($"Get-SnmpPort {at} -Busy 1 -Over 100ms"));

        string shown = string.Concat(Run($"Get-SnmpPort {at} -Over 100ms | Out-String -Width 200"));
        Assert.Matches(@"Gi1/0/2\s+Down\s+4h 0m\s+1 Gbps\s+0\s+0 bps\s+0%", shown);
    }

    /// <summary>The projection of a scope: hosts, groups, templates and triggers, from the module.</summary>
    [Fact]
    public void Export_projects_a_scope_of_the_config()
    {
        Run(Plan);

        string yaml = Run("Export-SnmpTemplate -Scope lab -TemplateName Acme").Single().BaseObject.ToString()!;

        Assert.Contains("host: core-1", yaml, StringComparison.Ordinal);
        Assert.Contains("template: Acme - ifTable", yaml, StringComparison.Ordinal);          // a template per variable
        Assert.Contains("template: Acme - sysName.0", yaml, StringComparison.Ordinal);
        Assert.Contains("port is down", yaml, StringComparison.Ordinal);
    }

    /// <summary>
    /// <b>A user is a verb, and its secrets are never text on a command line.</b> <c>Add-SnmpUser</c> writes
    /// <c>Security:Users</c> as the other builder verbs write their sections, with each secret a
    /// <c>SecureString</c> -- what <c>Read-Host -AsSecureString</c> and a vault hand over -- so no passphrase is typed
    /// where history, a transcript or script-block logging keeps it.
    /// </summary>
    [Fact]
    public void A_user_is_added_with_its_secrets_held_securely()
    {
        FathomConfig configuration = WithSecrets(Run("""
            $auth = ConvertTo-SecureString -String 'auth-passphrase-1' -AsPlainText -Force
            $priv = ConvertTo-SecureString -String 'priv-passphrase-1' -AsPlainText -Force
            New-FathomConfig | Set-FathomConfig
            Add-SnmpUser -Name ops -Auth HmacSha256 -AuthPassword $auth -Priv Aes128 -PrivPassword $priv | Out-Null
            (Get-FathomConfig).Options
            """));

        SnmpUserOptions user = Assert.Single(configuration.Security!.Users);
        Assert.Equal("ops", user.Name);
        Assert.Equal(AuthProtocol.HmacSha256, user.Auth);
        Assert.Equal("auth-passphrase-1", user.AuthPassword);
        Assert.Equal(PrivProtocol.Aes128, user.Priv);
        Assert.Equal("priv-passphrase-1", user.PrivPassword);
    }

    /// <summary>
    /// <c>-Auth SHA -Priv AES</c>, as snmpd.conf and the command line say them: the module took only the enumeration's
    /// names (<c>HmacSha1</c>), so an administrator's first try was refused.
    /// </summary>
    [Fact]
    public void A_users_protocols_are_named_as_snmpd_conf_names_them()
    {
        FathomConfig configuration = WithSecrets(Run("""
            $auth = ConvertTo-SecureString -String 'auth-passphrase-1' -AsPlainText -Force
            New-FathomConfig | Set-FathomConfig
            Add-SnmpUser -Name ops -Auth SHA -AuthPassword $auth -Priv AES-256C -PrivPassword $auth | Out-Null
            (Get-FathomConfig).Options
            """));

        SnmpUserOptions user = Assert.Single(configuration.Security!.Users);
        Assert.Equal((AuthProtocol.HmacSha1, PrivProtocol.Aes256Reeder), (user.Auth, user.Priv));
        using var shell = System.Management.Automation.PowerShell.Create();
        shell.Runspace = _runspace;
        shell.AddScript("New-FathomConfig | Set-FathomConfig; Add-SnmpUser -Name ops -Auth SHA3").Invoke();
        Assert.Contains("SHA-256", string.Join(" ", shell.Streams.Error.Select(error => error.ToString())), StringComparison.Ordinal);   // the names that would be
    }

    /// <summary>A credential is a user's name and authentication passphrase in the one object the shell already has for the pair.</summary>
    [Fact]
    public void A_credential_names_the_user_and_carries_its_passphrase()
    {
        FathomConfig configuration = WithSecrets(Run("""
            $credential = [pscredential]::new('ops', (ConvertTo-SecureString -String 'auth-passphrase-1' -AsPlainText -Force))
            New-FathomConfig | Set-FathomConfig
            Add-SnmpUser -Credential $credential -Auth HmacSha256 | Out-Null
            (Get-FathomConfig).Options
            """));

        SnmpUserOptions user = Assert.Single(configuration.Security!.Users);
        Assert.Equal("ops", user.Name);
        Assert.Equal("auth-passphrase-1", user.AuthPassword);
    }

    /// <summary>The same name again replaces that user whole, as a sink's or a watch's does: the last word written is the user.</summary>
    [Fact]
    public void Adding_a_user_again_replaces_it()
    {
        FathomConfig configuration = WithSecrets(Run("""
            $first = ConvertTo-SecureString -String 'first-passphrase' -AsPlainText -Force
            $second = ConvertTo-SecureString -String 'second-passphrase' -AsPlainText -Force
            New-FathomConfig | Set-FathomConfig
            Add-SnmpUser -Name ops -Auth HmacSha1 -AuthPassword $first | Out-Null
            Set-SnmpUser -Name ops -Auth HmacSha256 -AuthPassword $second | Out-Null
            (Get-FathomConfig).Options
            """));

        SnmpUserOptions user = Assert.Single(configuration.Security!.Users);
        Assert.Equal(AuthProtocol.HmacSha256, user.Auth);
        Assert.Equal("second-passphrase", user.AuthPassword);
    }

    /// <summary>
    /// <b>No cmdlet takes a secret as text.</b> Every parameter that names a passphrase, a password or a key is a
    /// <c>SecureString</c> or a <c>PSCredential</c>: a <c>string</c> one is a secret in the shell's history by design.
    /// </summary>
    [Fact]
    public void No_cmdlet_takes_a_secret_as_text()
    {
        string[] plain = [.. typeof(GetSnmpValueCommand).Assembly.GetTypes()
            .Where(type => type.GetCustomAttributes(typeof(CmdletAttribute), false).Length > 0)
            .SelectMany(type => type.GetProperties()
                .Where(property => property.GetCustomAttributes(typeof(ParameterAttribute), true).Length > 0)
                .Where(property => property.Name.Contains("Passphrase", StringComparison.OrdinalIgnoreCase)
                    || property.Name.Contains("Password", StringComparison.OrdinalIgnoreCase)
                    || property.Name.EndsWith("Key", StringComparison.Ordinal))
                .Where(property => property.PropertyType != typeof(System.Security.SecureString) && property.PropertyType != typeof(PSCredential))
                .Select(property => $"{type.Name}.{property.Name}: {property.PropertyType.Name}"))];

        Assert.Empty(plain);
    }
}
