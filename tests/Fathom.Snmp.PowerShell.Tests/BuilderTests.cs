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
/// <b>The module is a builder, and the environment is a drive.</b> A configuration is written a verb at a time down
/// the pipeline, targets come from anything with a name and an address, and once the context is set the tree
/// is <c>Fathom:\</c> — devices, their modules, their neighbours and their ARP caches as folders.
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

    // The context's configuration with its credentials: the view a reader sees withholds them, and reads back as what it views.
    private static FathomConfiguration WithSecrets(Collection<PSObject> results)
        => FathomConfiguration.Bind((System.Collections.IDictionary)FathomConfiguration.ToDictionary((FathomConfiguration)Assert.Single(results).BaseObject));

    private static string Text(PSObject item, string property) => item.Properties[property].Value?.ToString() ?? "";

    private string Plan => $$"""
        Set-FathomContext -Properties @{}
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
        $configuration = (Get-FathomContext).Options
        """;

    /// <summary>The context is written a noun at a time, targets come from an API's own records, and the configuration is what the fluent chain would have made.</summary>
    [Fact]
    public void The_module_writes_the_context_a_noun_at_a_time()
    {
        Run(Plan);
        var built = (FathomConfiguration)Run("$configuration").Single().BaseObject;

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
        var built = (FathomConfiguration)Run("""
            Set-FathomContext -Properties @{}
            Add-FathomEnvironment lab -Variables sysUpTime.0, @{ Name = 'cpu'; Objects = 'hrProcessorLoad'; Interval = '00:00:30' } | Out-Null
            Add-FathomPolicy deep -Effect Append -Add @{ Variables = @{ Name = 'neighbours'; Objects = 'lldpRemTable', 'lldpLocPortTable' } } | Out-Null
            (Get-FathomContext).Options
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
        shell.AddScript("Set-FathomContext -Properties @{}; Add-FathomEnvironment lab -Variables @{ Objcets = 'sysUpTime' }");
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
        var built = (FathomConfiguration)Run("""
            Set-FathomContext -Properties @{}
            Add-FathomPolicy slow-agents -When 'Tag("role") == "edge"' -Set @{
                MaxRepetitions = 10
                Breaker = @{ FailureRatio = 0.25; MinimumThroughput = 20; SamplingDuration = '1m'; BreakDuration = '15s' }
            } | Out-Null
            (Get-FathomContext).Options
            """).Single().BaseObject;

        FathomPolicySetOptions set = built.Policies["slow-agents"].Set!;
        Assert.Equal(10, set.MaxRepetitions);
        Assert.Equal(0.25, set.Breaker!.FailureRatio);
        Assert.Equal(20, set.Breaker.MinimumThroughput);
        Assert.Equal(TimeSpan.FromMinutes(1), set.Breaker.SamplingDuration);
        Assert.Equal(TimeSpan.FromSeconds(15), set.Breaker.BreakDuration);
    }

    /// <summary>
    /// The configuration round-trips through a file in either spelling, and the built object sets the context.
    /// <c>-IncludeSecret</c> because a round trip is exactly the case that needs the credentials: without it
    /// the file says <c>***</c>, which is the point of the rule below.
    /// </summary>
    [Fact]
    public void The_configuration_is_a_file_in_either_spelling_and_sets_the_context()
    {
        string folder = Directory.CreateTempSubdirectory("fathom-ps-").FullName;
        try
        {
            Run(Plan);
            Run($"$configuration | Export-FathomConfiguration '{Path.Combine(folder, "fathom.yaml")}' -IncludeSecret; $configuration | Export-FathomConfiguration '{Path.Combine(folder, "fathom.json")}' -IncludeSecret");
            var yaml = (FathomConfiguration)Run($"Import-FathomConfiguration '{Path.Combine(folder, "fathom.yaml")}'").Single().BaseObject;
            var json = (FathomConfiguration)Run($"Import-FathomConfiguration '{Path.Combine(folder, "fathom.json")}'").Single().BaseObject;
            Assert.Equal(FathomConfiguration.ToJson(yaml), FathomConfiguration.ToJson(json));
            Assert.Equal(["core-1", "core-2"], yaml.Environments["lab"].Scopes["hq"].Targets.Keys);

            Run("Set-FathomContext -Properties $configuration");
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

            Run($"$configuration | Export-FathomConfiguration '{path}'");
            string redacted = File.ReadAllText(path);
            Assert.DoesNotContain("public", redacted, StringComparison.Ordinal);
            Assert.Contains("***", redacted, StringComparison.Ordinal);

            Run($"$configuration | Export-FathomConfiguration '{path}' -IncludeSecret");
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

            Run($"$configuration | Export-FathomConfiguration '{path}' -WhatIf");
            Assert.False(File.Exists(path));

            File.WriteAllText(path, "kept");
            Exception refused = Assert.ThrowsAny<Exception>(() => Run($"$configuration | Export-FathomConfiguration '{path}' -NoClobber"));
            Assert.Contains("-NoClobber", refused.Message, StringComparison.Ordinal);
            Assert.Equal("kept", File.ReadAllText(path));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>
    /// <b>A hashtable is the configuration, in memory.</b> <c>Get-FathomConfiguration -AsHashtable</c> is the shape
    /// <c>Set-FathomContext -Properties</c> takes — what a person declares in the shell — so the shell's own cmdlets carry
    /// it: piped back into <c>Set-FathomContext</c>, or through <c>ConvertTo-Json</c> and <c>ConvertFrom-Json
    /// -AsHashtable</c>, it is the same configuration. Its secrets are withheld unless asked for, as an export's are. A
    /// file is not a hashtable: it is read where it lies, in any format, by the configuration's own providers.
    /// </summary>
    [Fact]
    public void The_configuration_is_a_hashtable_both_ways()
    {
        Run(Plan);
        Run("Set-FathomContext -Properties $configuration");
        string before = FathomConfiguration.ToJson((FathomConfiguration)Run("Get-FathomConfiguration").Single().BaseObject);

        object shape = Run("Get-FathomConfiguration -AsHashtable").Single().BaseObject;
        Assert.IsType<System.Collections.Specialized.OrderedDictionary>(shape);
        Assert.Equal("***", Run("(Get-FathomConfiguration -AsHashtable).Environments.lab.Community").Single().BaseObject);

        Run("Get-FathomConfiguration -AsHashtable -IncludeSecret | Set-FathomContext");
        Assert.Equal(before, FathomConfiguration.ToJson((FathomConfiguration)Run("Get-FathomConfiguration").Single().BaseObject));

        Run("Get-FathomConfiguration -AsHashtable -IncludeSecret | ConvertTo-Json -Depth 32 | ConvertFrom-Json -AsHashtable | Set-FathomContext");
        Assert.Equal(before, FathomConfiguration.ToJson((FathomConfiguration)Run("Get-FathomConfiguration").Single().BaseObject));
        Assert.Equal("public", Run("(Get-FathomConfiguration -AsHashtable -IncludeSecret).Environments.lab.Community").Single().BaseObject);
    }

    /// <summary>
    /// <b>The configuration's hashtable splats.</b> <c>Set-FathomContext</c>'s parameters are the configuration's own keys,
    /// so the hashtable that is the configuration is also its argument list: <c>Set-FathomContext @configuration</c> is
    /// <c>Set-FathomContext -Properties $configuration</c>, by PowerShell's own splatting.
    /// </summary>
    [Fact]
    public void The_configurations_hashtable_splats_onto_the_context()
    {
        Run(Plan);
        Run("Set-FathomContext -Properties $configuration");
        string before = FathomConfiguration.ToJson((FathomConfiguration)Run("Get-FathomConfiguration").Single().BaseObject);
        Run("$own = Get-FathomConfiguration -AsHashtable -IncludeSecret");

        Run("Set-FathomContext -Properties @{}");
        Run("Set-FathomContext @own");

        Assert.Equal(before, FathomConfiguration.ToJson((FathomConfiguration)Run("Get-FathomConfiguration").Single().BaseObject));
    }

    /// <summary>
    /// <b>Import takes a configuration however it is held</b> — a file (<c>-Path</c>), a hashtable (<c>-Properties</c>) or
    /// JSON text (<c>-Json</c>), in the configuration's own shape or a whole file's — and each is the same configuration;
    /// <c>Set-FathomContext -Json</c> sets the context from the text alike.
    /// </summary>
    [Fact]
    public void Import_takes_a_file_a_hashtable_or_JSON_text()
    {
        string folder = Directory.CreateTempSubdirectory("fathom-ps-").FullName;
        try
        {
            string path = Path.Combine(folder, "fathom.json");
            Run(Plan);
            Run($"$configuration | Export-FathomConfiguration -Path '{path}' -IncludeSecret");
            string expected = FathomConfiguration.ToJson((FathomConfiguration)Run($"Import-FathomConfiguration -Path '{path}'").Single().BaseObject);

            Run("Set-FathomContext -Properties $configuration");
            Run("$own = Get-FathomConfiguration -AsHashtable -IncludeSecret");
            Assert.Equal(expected, FathomConfiguration.ToJson((FathomConfiguration)Run("Import-FathomConfiguration -Properties $own").Single().BaseObject));
            Assert.Equal(expected, FathomConfiguration.ToJson((FathomConfiguration)Run("Import-FathomConfiguration -Json ($own | ConvertTo-Json -Depth 32)").Single().BaseObject));
            Assert.Equal(expected, FathomConfiguration.ToJson((FathomConfiguration)Run($"Import-FathomConfiguration -Json (Get-Content -Path '{path}' -Raw)").Single().BaseObject));

            Run("Set-FathomContext -Json ($own | ConvertTo-Json -Depth 32)");
            Assert.Equal(expected, FathomConfiguration.ToJson((FathomConfiguration)Run("Import-FathomConfiguration -Properties (Get-FathomConfiguration -AsHashtable -IncludeSecret)").Single().BaseObject));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>
    /// <b>A noun writes the context it is given</b>, and leaves the session's alone: <c>-Context</c> takes one
    /// <c>New-FathomContext</c> made, and the item handed back carries it, so the next verb binds it by name.
    /// </summary>
    [Fact]
    public void A_noun_writes_the_context_it_is_given()
    {
        var results = Run("""
            Set-FathomContext -Properties @{}
            $side = New-FathomContext
            Add-FathomEnvironment lab -Community public -Context $side | Out-Null
            Get-FathomEnvironment -Context $side | Add-SnmpTarget core-1 10.0.0.1 -Environment lab | Out-Null
            @($side.Options.Environments['lab'].Targets.Keys).Count
            @((Get-FathomContext).Options.Environments.Keys).Count
            (Get-SnmpTarget -Context $side).Name
            """);
        Assert.Equal(["1", "0", "core-1"], results.Select(item => item.ToString()));
    }

    /// <summary>
    /// <b>Add puts in, Set changes, Remove takes out</b>: Add refuses a name the context has, Set one it has not, and
    /// what Set leaves unsaid stays as it was.
    /// </summary>
    [Fact]
    public void Add_puts_in_Set_changes_and_Remove_takes_out()
    {
        Run("""
            Set-FathomContext -Properties @{}
            Add-FathomEnvironment lab -Community public -Timeout 3s | Out-Null
            Add-FathomScope lab dc-a/rack-4 -Interval 30s | Out-Null
            Add-SnmpTarget core-1 -Environment lab -Scope dc-a/rack-4 -Tags role=core | Out-Null
            Set-FathomEnvironment lab -Timeout 5s | Out-Null
            Set-SnmpTarget core-1 -Address 10.0.0.9 | Out-Null
            """);
        var built = (FathomConfiguration)Run("(Get-FathomContext).Options").Single().BaseObject;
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
        FathomConfiguration said = WithSecrets(Run("(Get-FathomContext).Options"));
        Assert.Equal(("public", null), (said.Environments["lab"].Community, said.Environments["lab"].Scopes["dc-a"].Scopes["rack-4"].Targets["core-1"].Community));
        Run("Get-SnmpTarget core-* | Remove-SnmpTarget -Confirm:$false; Remove-FathomScope lab dc-a -Confirm:$false");
        built = (FathomConfiguration)Run("(Get-FathomContext).Options").Single().BaseObject;
        Assert.Empty(built.Environments["lab"].Scopes);
        Run("Remove-FathomEnvironment lab -Confirm:$false");
        Assert.Empty(((FathomConfiguration)Run("(Get-FathomContext).Options").Single().BaseObject).Environments);
    }

    /// <summary>Removing a policy takes it out of every level that assigns it, so what is left still validates.</summary>
    [Fact]
    public void Removing_a_policy_unassigns_it_everywhere()
    {
        var built = (FathomConfiguration)Run("""
            Set-FathomContext -Properties @{}
            Add-FathomPolicy quiet -Effect Modify -Set @{ Interval = '5m' } | Out-Null
            Add-FathomEnvironment lab -Policies quiet | Out-Null
            Add-SnmpTarget core-1 -Environment lab -Policies quiet | Out-Null
            Remove-FathomPolicy quiet -Confirm:$false
            (Get-FathomContext).Options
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
            Run("Set-FathomContext -Properties $configuration");
            string session = FathomConfiguration.ToJson((FathomConfiguration)Run("Get-FathomConfiguration").Single().BaseObject);

            Run($"Export-FathomConfiguration -Path '{path}' {format} -IncludeSecret");
            var read = (FathomConfiguration)Run($"Import-FathomConfiguration -Path '{path}'").Single().BaseObject;

            Assert.Equal(session, FathomConfiguration.ToJson(read));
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
            Run($"$configuration | Export-FathomConfiguration -Path '{path}'");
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
            Run($"$configuration | Export-FathomConfiguration -Path '{path}' -IncludeSecret");
            Environment.SetEnvironmentVariable("Fathom__Environments__lab__Timeout", "00:00:07");
            Run($"Set-FathomContext -Path '{path}'");

            PSObject timeout = Run("Get-FathomConfiguration -Effective | Where-Object Key -eq 'Environments:lab:Timeout'").Single();
            Assert.Equal(("00:00:07", "environment variables"), (Text(timeout, "Value"), Text(timeout, "Source")));
        }
        finally
        {
            Environment.SetEnvironmentVariable("Fathom__Environments__lab__Timeout", null);
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>
    /// A session sets its context from a file as often as it likes. Each context ends the configuration it was read from,
    /// whose watcher -- an inotify instance on Linux, where a user has 128 -- would otherwise outlive it, until a set
    /// failed with "the configured user limit (128) on the number of inotify instances has been reached".
    /// </summary>
    [Fact]
    public void A_session_sets_its_context_from_a_file_more_often_than_linux_has_watchers()
    {
        string folder = Directory.CreateTempSubdirectory("fathom-ps-").FullName;
        try
        {
            string path = Path.Combine(folder, "fathom.yaml");
            File.WriteAllText(path, "Fathom:\n  Environments:\n    lab:\n      Variables:\n        - Objects: [ sysName ]\n");
            Run($"1..150 | ForEach-Object {{ Set-FathomContext -Path '{path}' }}");

            PSObject objects = Run("Get-FathomConfiguration -Effective | Where-Object Key -eq 'Environments:lab:Variables:0:Objects:0'").Single();
            Assert.Equal(("sysName", $"file {path}"), (Text(objects, "Value"), Text(objects, "Source")));
        }
        finally
        {
            Run("Set-FathomContext -Properties @{}");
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
            Run("$doc = Import-FathomConfiguration -Properties @{ Agents = @{ lab = @{ Bind = '127.0.0.1:16161'; Community = 'agent-secret'; Communities = @{ '10.0.0.0/8' = 'net-secret' } } } }");

            Run($"$doc | Export-FathomConfiguration '{path}'");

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
        Run("Set-FathomContext -Properties $configuration");

        Collection<PSObject> identities = Run("Get-SnmpIdentity");
        Assert.Equal(2, identities.Count);
        Assert.Contains("LLDP-MIB", (string[])identities[0].Properties["Modules"].Value);
        Assert.Equal("yes", Run("(Get-FathomContext).Environments.Targets['core-1'].Target.Tags['lldp']").Single().BaseObject.ToString());   // recomposed: the policy selected on what it said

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
    /// <b>The environment is a drive.</b> <c>Fathom:\lab\hq\core-1</c> is the device; beneath it the modules it
    /// implements, its neighbours and its ARP cache are folders; a neighbour that is in the tree is walked into.
    /// </summary>
    [Fact]
    public void The_environment_is_a_drive_you_walk_including_across_cables()
    {
        Run(Plan);
        Run("Set-FathomContext -Properties $configuration");

        Assert.Equal(["lab"], Run("Get-ChildItem Fathom:\\ -Name").Select(i => i.BaseObject.ToString()));
        Assert.Equal(["hq"], Run("Get-ChildItem Fathom:\\lab -Name").Select(i => i.BaseObject.ToString()));
        Assert.Equal(["core-1", "core-2"], Run("Get-ChildItem Fathom:\\lab\\hq -Name").Select(i => i.BaseObject.ToString()).Order());
        Assert.Contains("IF-MIB", Run("Get-ChildItem Fathom:\\lab\\hq\\core-1 -Name").Select(i => i.BaseObject.ToString()));   // the standard modules, before identify

        Assert.Equal("core-1", Text(Run("Get-Item Fathom:\\lab\\hq\\core-1\\SNMPv2-MIB\\sysName").Single(), "Value"));
        PSObject row = Run("Get-ChildItem Fathom:\\lab\\hq\\core-1\\IF-MIB\\ifTable").Single();
        Assert.IsType<Fathom.Mibs.IfMib.IfEntry>(row.BaseObject);                                                   // the row Get-SnmpTable writes: the compiled record
        Assert.Equal("Gi1/0/1", Text(row, "ifDescr"));
        Assert.Single(Run("Get-ChildItem Fathom:\\lab\\hq\\core-1\\IF-MIB\\ifTable | Where-Object ifDescr -eq 'Gi1/0/1'"));

        Assert.Equal(["core-2"], Run("Get-ChildItem Fathom:\\lab\\hq\\core-1\\neighbors -Name").Select(i => i.BaseObject.ToString()));
        PSObject link = Run("Get-Item Fathom:\\lab\\hq\\core-1\\neighbors\\core-2").Single();                       // a leaf that links: one path per device
        Assert.Equal(Drive("lab", "hq", "core-2"), Text(link, "Path"));
        Assert.Equal("Gi1/0/24", Text(link, "PortId"));
        Assert.Equal("core-2", Text(Run("Set-Location (Get-Item Fathom:\\lab\\hq\\core-1\\neighbors\\core-2).Path; Get-Item .\\SNMPv2-MIB\\sysName").Single(), "Value"));   // follow the link
        Assert.Equal("core-1", Text(Run("Get-SnmpNeighbor core-1 | Get-SnmpNeighbor | Get-SnmpValue -Object sysName.0").Single(), "Value"));            // two hops through the pipeline
        Assert.Equal(["10.40.0.9"], Run("Get-ChildItem Fathom:\\lab\\hq\\core-1\\arp -Name").Select(i => i.BaseObject.ToString()));

        Run("Get-SnmpIdentity | Out-Null");
        Run("Set-Location Fathom:\\");
        Assert.Equal(["IF-MIB", "IP-MIB", "LLDP-MIB", "arp", "neighbors"], Run("Get-ChildItem Fathom:\\lab\\hq\\core-1 -Name").Select(i => i.BaseObject.ToString()).Order(StringComparer.Ordinal));   // what it said it implements
    }

    /// <summary>A drive path the way the platform's provider writes one: <c>Fathom:\lab\hq</c> on Windows, <c>Fathom:/lab/hq</c> elsewhere.</summary>
    private static string Drive(params string[] segments)
        => "Fathom:" + Path.DirectorySeparatorChar + string.Join(Path.DirectorySeparatorChar, segments);

    /// <summary>
    /// <b>L8.</b> One separator on the drive: an item's PSPath, a neighbour's and an ARP entry's Path, and the
    /// location after following one, all in the platform provider's own separator — it was
    /// <c>Fathom:\lab/dc-a/core-1</c> beside <c>Get-Location</c>'s <c>Fathom:/lab/dc-a</c>.
    /// </summary>
    [Fact]
    public void The_drive_writes_every_path_with_the_platform_separator()
    {
        Run(Plan);
        Run("Set-FathomContext -Properties $configuration");

        string item = Text(Run("Get-Item Fathom:/lab/hq/core-1").Single(), "PSPath");
        string child = Text(Run("Get-ChildItem Fathom:/lab/hq").First(), "PSPath");
        string link = Text(Run("Get-Item Fathom:/lab/hq/core-1/neighbors/core-2").Single(), "Path");
        string location = Run("Set-Location Fathom:/lab/hq/core-1; (Get-Location).Path").Single().BaseObject.ToString()!;

        Assert.EndsWith(Drive("lab", "hq", "core-1"), item, StringComparison.Ordinal);
        Assert.StartsWith(Drive("lab", "hq"), child[(child.IndexOf("::", StringComparison.Ordinal) + 2)..], StringComparison.Ordinal);
        Assert.Equal(Drive("lab", "hq", "core-2"), link);
        Assert.Equal(Drive("lab", "hq", "core-1"), location);
    }

    /// <summary>The projection of a scope: hosts, groups, templates and triggers, from the module.</summary>
    [Fact]
    public void Export_projects_a_scope_of_the_context()
    {
        Run(Plan);
        Run("Set-FathomContext -Properties $configuration");

        string yaml = Run("Export-SnmpTemplate -Scope lab -TemplateName Acme").Single().BaseObject.ToString()!;

        Assert.Contains("host: core-1", yaml, StringComparison.Ordinal);
        Assert.Contains("template: Acme - ifTable", yaml, StringComparison.Ordinal);          // a template per variable
        Assert.Contains("template: Acme - sysName.0", yaml, StringComparison.Ordinal);
        Assert.Contains("port is down", yaml, StringComparison.Ordinal);
    }

    /// <summary>
    /// <b>A secret the shell holds is the secret it holds.</b> A <c>SecureString</c> under <c>AuthPassword</c> reached the
    /// configuration as the text <c>System.Security.SecureString</c> -- its type's name -- so the one way to keep a
    /// passphrase out of history and transcripts produced a user who could never authenticate.
    /// </summary>
    [Fact]
    public void A_secure_string_in_a_configuration_is_the_passphrase_it_holds()
    {
        string views = string.Join("\n", Run("""
            $auth = ConvertTo-SecureString -String 'auth-passphrase-1' -AsPlainText -Force
            Set-FathomContext -Security @{ Users = @(@{ Name = 'ops'; Auth = 'HmacSha256'; AuthPassword = $auth }) }
            $path = Join-Path ([IO.Path]::GetTempPath()) "fathom-secure-$PID.yaml"
            (Get-FathomContext).Options | Export-FathomConfiguration -Path $path -IncludeSecret
            Get-Content -Path $path -Raw
            Remove-Item -Path $path
            """).Select(item => item.ToString()));

        Assert.Contains("AuthPassword: auth-passphrase-1", views, StringComparison.Ordinal);
        Assert.DoesNotContain("SecureString", views, StringComparison.Ordinal);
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
        FathomConfiguration configuration = WithSecrets(Run("""
            $auth = ConvertTo-SecureString -String 'auth-passphrase-1' -AsPlainText -Force
            $priv = ConvertTo-SecureString -String 'priv-passphrase-1' -AsPlainText -Force
            Set-FathomContext -Properties @{}
            Add-SnmpUser -Name ops -Auth HmacSha256 -AuthPassword $auth -Priv Aes128 -PrivPassword $priv | Out-Null
            (Get-FathomContext).Options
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
        FathomConfiguration configuration = WithSecrets(Run("""
            $auth = ConvertTo-SecureString -String 'auth-passphrase-1' -AsPlainText -Force
            Set-FathomContext -Properties @{}
            Add-SnmpUser -Name ops -Auth SHA -AuthPassword $auth -Priv AES-256C -PrivPassword $auth | Out-Null
            (Get-FathomContext).Options
            """));

        SnmpUserOptions user = Assert.Single(configuration.Security!.Users);
        Assert.Equal((AuthProtocol.HmacSha1, PrivProtocol.Aes256Reeder), (user.Auth, user.Priv));
        using var shell = System.Management.Automation.PowerShell.Create();
        shell.Runspace = _runspace;
        shell.AddScript("Set-FathomContext -Properties @{}; Add-SnmpUser -Name ops -Auth SHA3").Invoke();
        Assert.Contains("SHA-256", string.Join(" ", shell.Streams.Error.Select(error => error.ToString())), StringComparison.Ordinal);   // the names that would be
    }

    /// <summary>A credential is a user's name and authentication passphrase in the one object the shell already has for the pair.</summary>
    [Fact]
    public void A_credential_names_the_user_and_carries_its_passphrase()
    {
        FathomConfiguration configuration = WithSecrets(Run("""
            $credential = [pscredential]::new('ops', (ConvertTo-SecureString -String 'auth-passphrase-1' -AsPlainText -Force))
            Set-FathomContext -Properties @{}
            Add-SnmpUser -Credential $credential -Auth HmacSha256 | Out-Null
            (Get-FathomContext).Options
            """));

        SnmpUserOptions user = Assert.Single(configuration.Security!.Users);
        Assert.Equal("ops", user.Name);
        Assert.Equal("auth-passphrase-1", user.AuthPassword);
    }

    /// <summary>The same name again replaces that user whole, as a sink's or a watch's does: the last word written is the user.</summary>
    [Fact]
    public void Adding_a_user_again_replaces_it()
    {
        FathomConfiguration configuration = WithSecrets(Run("""
            $first = ConvertTo-SecureString -String 'first-passphrase' -AsPlainText -Force
            $second = ConvertTo-SecureString -String 'second-passphrase' -AsPlainText -Force
            Set-FathomContext -Properties @{}
            Add-SnmpUser -Name ops -Auth HmacSha1 -AuthPassword $first | Out-Null
            Set-SnmpUser -Name ops -Auth HmacSha256 -AuthPassword $second | Out-Null
            (Get-FathomContext).Options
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
