// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections;
using System.Collections.ObjectModel;
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using System.Net;
using Fathom.Mibs;
using Fathom.Snmp;
using Xunit;

namespace Fathom.PowerShell.Tests;

/// <summary>
/// <b>What the module says about itself and its objects.</b> The manifest tells the gallery what the module is; the
/// format file gives every type a cmdlet or the <c>Fathom:</c> drive writes a view; and every view is for the person at
/// the prompt while the object is for the script: a view shows names, values and states, and never what a machine keys
/// on (an OID, a chassis ID, a USM key, a community), which the object still holds for <c>Select-Object</c>.
/// </summary>
public sealed class ModuleMetadataTests : IAsyncLifetime
{
    private static readonly string ModuleFolder = Path.GetDirectoryName(typeof(GetSnmpValueCommand).Assembly.Location)!;

    private ISnmpListener _device = null!;
    private Runspace _runspace = null!;

    public ValueTask InitializeAsync()
    {
        SnmpVariableSet system = SnmpVariableSet.From(
        [
            new Varbind(Oid.Parse("1.3.6.1.2.1.1.1.0"), SnmpValue.OctetString("a served switch"u8.ToArray())),
            new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1"u8.ToArray())),
            new Varbind(Oid.Parse("1.3.6.1.2.1.31.1.1.1.1.1"), SnmpValue.OctetString("Gi1/0/1"u8.ToArray())),   // ifName.1
        ], SnmpMib.Default);
        SnmpVariableSet arp = SnmpVariableSet.From([new IpMib.IpNetToPhysicalEntry { Index = Oid.Parse("1.1.4.10.40.0.9"), IpNetToPhysicalPhysAddress = System.Net.NetworkInformation.PhysicalAddress.Parse("AA-BB-CC-DD-EE-09"), IpNetToPhysicalType = IpMib.IpNetToPhysicalTypeValue.Dynamic, IpNetToPhysicalState = IpMib.IpNetToPhysicalStateValue.Reachable }]);
        _device = system.With(arp).Serve();

        InitialSessionState state = InitialSessionState.CreateDefault();
        state.ImportPSModule(Path.Combine(ModuleFolder, "Fathom.Snmp.psd1"));   // as Import-Module loads it: the manifest, with its types and format files
        _runspace = RunspaceFactory.CreateRunspace(state);
        _runspace.Open();
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        _runspace.Dispose();
        await _device.DisposeAsync();
    }

    private string Address => $"127.0.0.1:{_device.EndPoint.Port}";

    private Collection<PSObject> Run(string script, IDictionary? variables = null)
    {
        using var shell = System.Management.Automation.PowerShell.Create();
        shell.Runspace = _runspace;
        if (variables is not null)
            foreach (DictionaryEntry variable in variables) _runspace.SessionStateProxy.SetVariable((string)variable.Key, variable.Value);
        shell.AddScript(script);
        Collection<PSObject> results = shell.Invoke();
        Assert.False(shell.HadErrors, string.Join("; ", shell.Streams.Error.Select(e => e.ToString())));
        return results;
    }

    // The objects the module writes, each as a cmdlet or the drive hands it over, with what a machine keys on in each.
    private static Dictionary<string, object> Written()
    {
        var local = new SnmpPort("core-1", 1, "Gi1/0/1", "uplink");
        var far = new SnmpPort("core-2", 0, "Gi1/0/24", null);
        var identity = new SnmpDeviceIdentity(Oid.Parse("1.3.6.1.4.1.8072.3.2.10"), "linux", "netSnmp", 8072, "Fathom lab switch", ["IF-MIB", "IP-MIB"], []);
        return new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["neighbor"] = new SnmpNeighbor(local, "00:1A:2B:00:00:02", LldpMib.LldpChassisIdSubtype.MacAddress, "Gi1/0/24", null, "core-2", "a switch", [IPAddress.Loopback]),
            ["link"] = new SnmpLink(local, far),
            ["port"] = local,
            ["identity"] = GetSnmpIdentityCommand.View("core-1", identity),
            ["notification"] = new SnmpNotification(new IPEndPoint(IPAddress.Loopback, 162), SnmpVersion.V2c, PduType.TrapV2, Oid.Parse("1.3.6.1.6.3.1.1.5.3"), TimeSpan.FromHours(3),
                [new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.1.2"), SnmpValue.Integer(2))])
            { Community = "s3cret-community" },
            ["probe"] = new SnmpTargetProbe("core-1", new IPEndPoint(IPAddress.Loopback, 161), true, TimeSpan.FromMilliseconds(1), true, TimeSpan.FromMilliseconds(2), "core-1", TimeSpan.FromHours(3), null),
            ["effective"] = new FathomEffectiveValue("Environments:lab:Retries", "1", "code"),
            ["setting"] = new FathomEffectiveSetting("Retries", "1", "environment lab"),
            ["set"] = SnmpVariableSet.From([new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1"u8.ToArray()))], SnmpMib.Default),
            ["module"] = SnmpMib.Default.Modules["IF-MIB"],
        };
    }

    private const string Context = """
        Set-FathomContext -Properties @{
            Environments = @{ lab = @{ Community = 'public'; Scopes = @{ 'dc-a' = @{ Targets = @( @{ Name = 'core-1'; Address = '{ADDRESS}' } ) } } } }
            Security = @{ Users = @( @{ Name = 'ops'; Auth = 'SHA-256'; AuthPassword = 'auth-pass-shown-nowhere' } ) }
            Watches = @{ system = @{ Objects = @('sysName'); Interval = '30s' } }
        }
        """;

    /// <summary>
    /// <b>Every type the module writes has a view</b>: each type a cmdlet declares it writes, by its .NET type or the type
    /// name its objects carry, and each the <c>Fathom:</c> drive hands back. A type with none prints every public property,
    /// identifiers and all.
    /// </summary>
    [Fact]
    public void Every_type_a_cmdlet_or_the_drive_writes_has_a_view()
    {
        // What has no view of its own, and why: text, nothing, a hashtable (the shell's own view), and records whose
        // columns are a table's or a compiled module's, each given its default columns as it is written.
        string[] own = ["System.String", "System.Void", "System.Collections.Specialized.OrderedDictionary", "System.Collections.Generic.IReadOnlyDictionary`2", "System.Management.Automation.PSObject", SnmpRowView.TypeName];
        var declared = new SortedSet<string>(StringComparer.Ordinal);
        foreach (Type cmdlet in typeof(GetSnmpValueCommand).Assembly.GetTypes().Where(type => type.GetCustomAttributes(typeof(CmdletAttribute), false).Length > 0))
            foreach (OutputTypeAttribute output in cmdlet.GetCustomAttributes(typeof(OutputTypeAttribute), false).Cast<OutputTypeAttribute>())
                foreach (PSTypeName name in output.Type) declared.Add(name.Name);

        // The drive's items: a level of the tree, a device in it, a module, a table, a scalar's sample, neighbours, ARP entries.
        string[] drive = [typeof(FathomEnvironments).FullName!, typeof(FathomEnvironment).FullName!, typeof(FathomScope).FullName!, typeof(FathomTargetNode).FullName!,
            typeof(SnmpTarget).FullName!, typeof(MibModule).FullName!, typeof(MibNode).FullName!, typeof(SnmpVariableSample).FullName!, typeof(SnmpNeighbor).FullName!,
            "Fathom.SnmpArpEntry", typeof(SnmpPort).FullName!, typeof(SnmpVariableEntry).FullName!];
        string[] wanted = [.. declared.Concat(drive).Distinct().Except(own)];

        Collection<PSObject> viewed = Run("$wanted | ForEach-Object { if (Get-FormatData -TypeName $_) { $_ } }", new Dictionary<string, object> { ["wanted"] = wanted });
        Assert.Equal(wanted.Order(StringComparer.Ordinal), viewed.Select(name => name.ToString()).Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// <b>No view shows what a machine keys on, and the object still holds it.</b> Each object is rendered both ways a
    /// person sees it (its default view and Format-List), and neither holds the OID, chassis ID, key, community or
    /// password it carries; each is still a member a script reads or selects.
    /// </summary>
    [Fact]
    public void No_view_shows_what_a_machine_keys_on_and_the_object_still_holds_it()
    {
        Run(Context.Replace("{ADDRESS}", Address, StringComparison.Ordinal));
        Dictionary<string, object> written = Written();
        (string Shown, string Hidden, string Held)[] cases =
        [
            ("(Get-SnmpValue -Target core-1 -Object sysName)", "1.3.6.1.2.1.1.5.0", "$it.Oid"),
            ("(Get-SnmpMibNode -Name sysName)", "1.3.6.1.2.1.1.5", "$it.Oid.Text"),
            ("(ConvertTo-SnmpUsmKey -Passphrase (ConvertTo-SecureString -String 'auth-pass' -AsPlainText -Force) -Priv Aes128)", "C053D90769E3867D14A70DE15F69BC2E500F77F5CEDC2CD8B32A8FB1B60A4DC6", "$it.AuthKey"),
            ("$neighbor", "00:1A:2B:00:00:02", "$it.ChassisId"),
            ("$identity", "1.3.6.1.4.1.8072.3.2.10", "$it.ObjectId"),
            ("$notification", "s3cret-community", "$it.Community"),
            ("$notification", "1.3.6.1.6.3.1.1.5.3", "$it.TrapOid.Text"),
            ("(Get-FathomConfiguration -AsHashtable -IncludeSecret | New-FathomConfiguration)", "auth-pass-shown-nowhere", "$it.Security.Users[0].AuthPassword"),
        ];

        foreach ((string shown, string hidden, string held) in cases)
        {
            string rendered = string.Concat(Run($"$it = {shown}; $it | Out-String -Width 200; $it | Format-List | Out-String -Width 200", written).Select(line => line.ToString()));
            Assert.False(rendered.Contains(hidden, StringComparison.OrdinalIgnoreCase), $"{shown} shows {hidden}:\n{rendered}");
            Assert.Equal(hidden, Run($"$it = {shown}; {held}", written).Single().ToString(), ignoreCase: true);
        }
    }

    /// <summary>
    /// <b>Every view renders without an error.</b> A script block in a view that throws prints an empty cell and says
    /// nothing; asked to (<c>-DisplayError</c>), the formatter writes <c>#ERR</c> instead, and no view of the module may.
    /// </summary>
    [Fact]
    public void Every_view_renders_without_an_error()
    {
        Run(Context.Replace("{ADDRESS}", Address, StringComparison.Ordinal));
        Dictionary<string, object> written = Written();
        string[] objects =
        [
            .. written.Keys.Select(name => "$" + name),
            "(Get-SnmpValue -Target core-1 -Object sysName)", "(Get-SnmpMibNode -Name ifEntry)", "(Get-SnmpArpEntry -Target core-1)",
            "(Get-FathomConfiguration)", "(New-FathomConfiguration)", "(Get-FathomConfiguration -Effective)", "(Get-FathomConfiguration -Target core-1)",
            "(Get-FathomContext)", "(Get-Item -Path Fathom:/lab)", "(Get-Item -Path Fathom:/)", "(Get-FathomContext).Environments.Targets",
            "(Get-ChildItem -Path Fathom:/lab/dc-a)", "$set.Entries", "$link.A",
            "(ConvertTo-SnmpUsmKey -Passphrase (ConvertTo-SecureString -String 'auth-pass' -AsPlainText -Force))",
        ];

        foreach (string shown in objects)
        {
            string rendered = string.Concat(Run($"Write-Output -NoEnumerate {shown} | Format-Table -DisplayError | Out-String -Width 200; Write-Output -NoEnumerate {shown} | Format-List -DisplayError | Out-String -Width 200", written).Select(line => line.ToString()));
            Assert.False(rendered.Contains("#ERR", StringComparison.Ordinal), $"{shown}:\n{rendered}");
            Assert.False(string.IsNullOrWhiteSpace(rendered), $"{shown} rendered nothing");
        }
    }

    /// <summary>
    /// <b>A scalar is named bare on the screen and keeps its instance on the object.</b> <c>sysName</c> has one instance,
    /// <c>.0</c>, which tells a person nothing, so a view shows <c>sysName</c>; a column's row keeps its instance
    /// (<c>ifName.1</c>), which says which row. <c>Object.Name</c> is the instance, for a script.
    /// </summary>
    [Fact]
    public void A_scalar_is_named_bare_on_the_screen_and_keeps_its_instance_on_the_object()
    {
        Run(Context.Replace("{ADDRESS}", Address, StringComparison.Ordinal));
        Collection<PSObject> said = Run("""
            $scalar = Get-SnmpValue -Target core-1 -Object sysName
            $row = Get-SnmpValue -Target core-1 -Object ifName
            $shown = ($scalar, $row | Out-String -Width 200) + ($scalar | Format-List | Out-String -Width 200)
            $shown -match 'sysName\.0'
            $shown -match '\bsysName\b'
            $shown -match 'ifName\.1'
            $scalar.Object.Name
            """);
        Assert.Equal(["False", "True", "True", "sysName.0"], said.Select(value => value.ToString()));
    }

    /// <summary>A neighbour cache entry names its interface as an operator knows it, read once for the interfaces the cache names; the number stays on the entry.</summary>
    [Fact]
    public void An_ARP_entry_names_its_interface()
    {
        Collection<PSObject> said = Run($"$entry = Get-SnmpArpEntry -Target {Address} -Community public; $entry.InterfaceName; $entry.Interface; ($entry | Out-String -Width 200) -match 'Gi1/0/1'");
        Assert.Equal(["Gi1/0/1", "1", "True"], said.Select(value => value.ToString()));
    }

    /// <summary>A device with no ifXTable names its interfaces by ifDescr: asked apart from ifName, which it cannot answer.</summary>
    [Fact]
    public async Task An_ARP_entry_names_its_interface_by_ifDescr_where_there_is_no_ifName()
    {
        await using ISnmpListener old = SnmpVariableSet.From([new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.2.1"), SnmpValue.OctetString("eth0"u8.ToArray()))], SnmpMib.Default)   // ifDescr.1
            .With(SnmpVariableSet.From([new IpMib.IpNetToPhysicalEntry { Index = Oid.Parse("1.1.4.10.40.0.9"), IpNetToPhysicalPhysAddress = System.Net.NetworkInformation.PhysicalAddress.Parse("AA-BB-CC-DD-EE-09"), IpNetToPhysicalType = IpMib.IpNetToPhysicalTypeValue.Dynamic, IpNetToPhysicalState = IpMib.IpNetToPhysicalStateValue.Reachable }]))
            .Serve();

        Assert.Equal("eth0", Run($"(Get-SnmpArpEntry -Target 127.0.0.1:{old.EndPoint.Port} -Community public).InterfaceName").Single().ToString());
    }

    /// <summary>
    /// <b>The manifest tells the gallery what the module is</b> (PowerShell Gallery publishing guidelines): a description,
    /// its author, a project site, a license, release notes, the edition and platform tags its search filters by, and an
    /// export list that names every cmdlet the assembly holds and nothing else, with no wildcard. PowerShell's own check
    /// of a manifest passes, and the types and format files it names ship beside it.
    /// </summary>
    [Fact]
    public void The_manifest_tells_the_gallery_what_the_module_is()
    {
        string path = Path.Combine(ModuleFolder, "Fathom.Snmp.psd1");
        var manifest = (Hashtable)Run($"Import-PowerShellDataFile -LiteralPath '{path}'").Single().BaseObject;
        var data = (Hashtable)((Hashtable)manifest["PrivateData"]!)["PSData"]!;

        Assert.True(((string)manifest["Description"]!).Length > 100, "the description is what the gallery's page leads with");
        Assert.False(string.IsNullOrWhiteSpace((string?)manifest["Author"]));
        Assert.All(["ProjectUri", "LicenseUri", "ReleaseNotes"], key => Assert.StartsWith("https://", (string)data[key]!, StringComparison.Ordinal));
        Assert.Superset(new HashSet<string>(["PSEdition_Core", "Windows", "Linux", "MacOS"]), new HashSet<string>(((object[])data["Tags"]!).Cast<string>()));
        Assert.Equal(["Core"], ((object[])manifest["CompatiblePSEditions"]!).Cast<string>());

        string[] compiled = [.. typeof(GetSnmpValueCommand).Assembly.GetTypes()
            .SelectMany(type => type.GetCustomAttributes(typeof(CmdletAttribute), false).Cast<CmdletAttribute>())
            .Select(cmdlet => $"{cmdlet.VerbName}-{cmdlet.NounName}").Order(StringComparer.Ordinal)];
        Assert.Equal(compiled, ((object[])manifest["CmdletsToExport"]!).Cast<string>().Order(StringComparer.Ordinal));
        Assert.All(["FunctionsToExport", "VariablesToExport", "AliasesToExport"], key => Assert.Empty((object[])manifest[key]!));
        Assert.All(((object[])manifest["FormatsToProcess"]!).Concat((object[])manifest["TypesToProcess"]!).Cast<string>(), file => Assert.True(File.Exists(Path.Combine(ModuleFolder, file)), file));

        Assert.Equal("Fathom.Snmp", Run($"(Test-ModuleManifest -Path '{path}' -ErrorAction Stop).Name").Single().ToString());
    }
}
