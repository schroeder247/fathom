// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Mibs;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Cli.Tests;

/// <summary>
/// <b><c>fathom get</c> stays one line; <c>--config</c> makes it a powerhouse.</b> With a configuration, a target
/// is a name in it and a scope is a path in it, and the commands that only make sense over a tree exist.
/// </summary>
public sealed class ConfigOptionTests : IAsyncLifetime
{
    private ISnmpListener _device = null!;
    private string _folder = null!;

    public ValueTask InitializeAsync()
    {
        _device = SnmpVariableSet.From(new SnmpV2Mib.SystemGroup { SysDescr = "a served switch", SysName = "core-1", SysObjectID = Oid.Parse("1.3.6.1.4.1.8072.3.2.10"), SysUpTime = TimeSpan.FromMinutes(1) })
            .With(SnmpVariableSet.From([new SnmpV2Mib.SysOREntry { Index = Oid.Parse("1"), SysORID = IfMib.Module.Identity!.Value, SysORDescr = "IF-MIB", SysORUpTime = TimeSpan.Zero }]))
            .With(SnmpVariableSet.From([new IfMib.IfEntry { Index = Oid.Parse("1"), IfIndex = 1, IfDescr = "eth0", IfOperStatus = IfMib.IfOperStatusValue.Up, IfInOctets = new Counter32(500) }]))
            .With(Lldp())
            .Serve();
        _folder = Directory.CreateTempSubdirectory("fathom-configuration-").FullName;
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await _device.DisposeAsync();
        Directory.Delete(_folder, recursive: true);
    }

    // What core-1 hears on LLDP: core-2 on its port Gi1/0/1, managed at 10.40.0.2.
    private static SnmpVariableSet Lldp() =>
        SnmpVariableSet.From([new LldpMib.LldpLocPortEntry { Index = Oid.Parse("1"), LldpLocPortIdSubtype = LldpMib.LldpPortIdSubtype.InterfaceName, LldpLocPortId = "Gi1/0/1"u8.ToArray(), LldpLocPortDesc = "uplink" }])
            .With(SnmpVariableSet.From([new LldpMib.LldpRemEntry { Index = Oid.Parse("0.1.1"), LldpRemChassisIdSubtype = LldpMib.LldpChassisIdSubtype.MacAddress, LldpRemChassisId = [0, 0x11, 0x22, 0x33, 0x44, 0x02], LldpRemPortIdSubtype = LldpMib.LldpPortIdSubtype.InterfaceName, LldpRemPortId = "Gi1/0/24"u8.ToArray(), LldpRemSysName = "core-2" }]))
            .With(SnmpVariableSet.From([new LldpMib.LldpRemManAddrEntry { Index = Oid.Parse("0.1.1.1.4.10.40.0.2"), LldpRemManAddrIfSubtype = LldpMib.LldpManAddrIfSubtype.IfIndex, LldpRemManAddrIfId = 1 }]));

    private string Configuration(string extension)
    {
        string path = Path.Combine(_folder, "fathom" + extension);
        File.WriteAllText(path, extension is ".yaml"
            ? $$"""
              Fathom:
                Environments:
                  acme:
                    Scopes:
                      hq:
                        Targets:
                          - { Name: core-1, Address: "127.0.0.1:{{_device.EndPoint.Port}}", Tags: { role: core } }
                      named:
                        Targets:
                          - { Name: by-name, Address: "localhost:{{_device.EndPoint.Port}}" }
                Watches:
                  ports: { Objects: [ ifTable ], Interval: 00:00:30, Rules: [ { When: 'Object.Name == "ifOperStatus" && Value.ToInt64() == 2', Level: Warning, Message: port is down } ] }
              """
            : $$"""
              { "Fathom": { "Environments": { "acme": { "Scopes": { "hq": { "Targets": [ { "Name": "core-1", "Address": "127.0.0.1:{{_device.EndPoint.Port}}", "Tags": { "role": "core" } } ] } } } },
                            "Watches": { "ports": { "Objects": [ "ifTable" ], "Interval": "00:00:30" } } } }
              """);
        return path;
    }

    [Fact]
    public async Task A_target_is_a_name_in_the_configuration_and_a_scope_is_a_path()
    {
        string configuration = Configuration(".yaml");

        (int code, string output, string error) = await Cli.RunAsync("get", "core-1", "sysName.0", "--config", configuration);
        Assert.Equal(0, code);
        Assert.Contains("core-1\tsysName = core-1", output, StringComparison.Ordinal);
        Assert.Equal("", error);

        (code, output, _) = await Cli.RunAsync("walk", "acme/hq", "system", "--config", configuration);
        Assert.Equal(0, code);
        Assert.Contains("sysDescr = a served switch", output, StringComparison.Ordinal);

        (code, _, error) = await Cli.RunAsync("get", "edge-9", "sysName.0", "--config", configuration);
        Assert.Equal(2, code);
        Assert.Contains("'edge-9' is not a target, an environment or a scope path", error, StringComparison.Ordinal);
    }

    /// <summary>Two names on one address, in different scopes, are two targets of the configuration: each is read by its name.</summary>
    /// <summary>
    /// <b>A word on the command line beside a name in the configuration is that word.</b> Precedence is option, then
    /// environment, then file: a community, a timeout, a version or a user given here reaches the configuration's
    /// target over what the file says, rather than being taken and silently ignored.
    /// </summary>
    [Fact]
    public async Task An_option_given_beside_a_configured_target_overrides_the_configurations_word()
    {
        await using ISnmpListener guarded = SnmpVariableSet.From(
            [new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("guarded-1"u8.ToArray()))], SnmpMib.Default).Serve(community: "s3cret-ro");
        string configuration = Path.Combine(_folder, "guarded.yaml");
        File.WriteAllText(configuration, $$"""
            Fathom:
              Environments:
                lab:
                  Community: public
                  Timeout: 500ms
                  Retries: 0
                  Targets:
                    - { Name: guarded, Address: "127.0.0.1:{{guarded.EndPoint.Port}}" }
            """);

        (int asFiled, _, _) = await Cli.RunAsync("get", "guarded", "sysName.0", "--config", configuration);
        (int code, string output, string error) = await Cli.RunAsync("get", "guarded", "sysName.0", "--config", configuration, "--community", "s3cret-ro");

        Assert.Equal(3, asFiled);                                                                   // the file's community: no answer
        Assert.True(code == 0, error);
        Assert.Contains("guarded-1", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Two_names_on_one_address_are_each_a_target_of_the_configuration()
    {
        string configuration = Path.Combine(_folder, "three.yaml");
        File.WriteAllText(configuration, $$"""
            Fathom:
              Environments:
                lab:
                  Scopes:
                    a: { Targets: [ { Name: ta, Address: "127.0.0.1:{{_device.EndPoint.Port}}" } ] }
                    b: { Targets: [ { Name: tb, Address: "127.0.0.1:1" } ] }
                    c: { Targets: [ { Name: tc, Address: "127.0.0.1:{{_device.EndPoint.Port}}" } ] }
            """);

        (int code, string output, string error) = await Cli.RunAsync("get", "tc", "sysName.0", "--config", configuration);

        Assert.Equal("", error);
        Assert.Equal(0, code);
        Assert.Contains("tc\tsysName = core-1", output, StringComparison.Ordinal);
    }

    /// <summary>
    /// A configuration target addressed by host name is identified like the rest: the read resolves the name, so
    /// nothing on the way (the tree, the stderr log) may ask the unresolved target for its endpoint first.
    /// </summary>
    [Fact]
    public async Task Identify_reads_a_target_the_configuration_addresses_by_host_name()
    {
        string configuration = Path.Combine(_folder, "named.yaml");
        File.WriteAllText(configuration, $$"""
            Fathom:
              Environments:
                lab:
                  Targets: [ { Name: core-1, Address: "localhost:{{_device.EndPoint.Port}}" } ]
            """);

        (int code, string output, string error) = await Cli.RunAsync("identify", "--config", configuration);

        Assert.DoesNotContain("unresolved", error, StringComparison.Ordinal);
        Assert.Equal(0, code);
        Assert.Contains("core-1\t", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Identify_asks_every_device_what_it_is()
    {
        (int code, string output, _) = await Cli.RunAsync("identify", "acme", "--config", Configuration(".json"));

        Assert.Equal(0, code);
        Assert.Contains("core-1\t", output, StringComparison.Ordinal);
        Assert.Contains("IF-MIB", output, StringComparison.Ordinal);
    }

    /// <summary>The tree's commands write the same formats: identify and neighbors as JSON a program parses.</summary>
    [Fact]
    public async Task Identify_and_neighbors_as_json_parse()
    {
        string configuration = Configuration(".json");

        (int code, string output, string error) = await Cli.RunAsync("identify", "acme/hq", "--config", configuration, "--output", "json");
        Assert.True(code == 0, error);
        using (var identified = System.Text.Json.JsonDocument.Parse(output))
        {
            System.Text.Json.JsonElement core = Assert.Single(identified.RootElement.EnumerateArray());
            Assert.Equal("core-1", core.GetProperty("target").GetString());
            Assert.True(core.GetProperty("answered").GetBoolean());
            Assert.Contains("IF-MIB", core.GetProperty("modules").GetString(), StringComparison.Ordinal);
        }

        (code, output, error) = await Cli.RunAsync("neighbors", "acme/hq", "--config", configuration, "--output", "json");
        Assert.True(code == 0, error);
        using var heard = System.Text.Json.JsonDocument.Parse(output);
        System.Text.Json.JsonElement neighbor = Assert.Single(heard.RootElement.EnumerateArray());
        Assert.Equal("core-1", neighbor.GetProperty("target").GetString());
        Assert.Equal("core-2", neighbor.GetProperty("neighbor").GetString());
    }

    [Fact]
    public async Task Export_projects_the_configuration_into_hosts_and_templates()
    {
        (int code, string output, _) = await Cli.RunAsync("export", "acme", "--config", Configuration(".yaml"), "--template-name", "Acme");

        Assert.Equal(0, code);
        Assert.Contains("hosts:", output, StringComparison.Ordinal);
        Assert.Contains("host: core-1", output, StringComparison.Ordinal);
        Assert.Contains("template: Acme - ports", output, StringComparison.Ordinal);
        Assert.Contains("last(/Acme - ports/ifOperStatus[{#SNMPINDEX}])=2", output, StringComparison.Ordinal);
    }

    /// <summary>The CLI's scope export to Prometheus carries the same lookups as the module's: ifTable's series labelled by ifDescr.</summary>
    [Fact]
    public async Task A_prometheus_scope_export_labels_a_table_by_its_lookups()
    {
        (int code, string output, _) = await Cli.RunAsync("export", "acme", "--config", Configuration(".yaml"), "--format", "prometheus");

        Assert.Equal(0, code);
        Assert.Contains("lookups:", output, StringComparison.Ordinal);
        Assert.Contains("lookup: ifDescr", output, StringComparison.Ordinal);
    }

    /// <summary>A scope's Prometheus module takes its name from --template-name, as a device's does; the scope's name otherwise.</summary>
    [Fact]
    public async Task A_prometheus_scope_export_is_named_by_template_name()
    {
        (int named, string output, _) = await Cli.RunAsync("export", "acme", "--config", Configuration(".yaml"), "--format", "prometheus", "--template-name", "acme_switches");
        (int unnamed, string fallback, _) = await Cli.RunAsync("export", "acme", "--config", Configuration(".yaml"), "--format", "prometheus");

        Assert.Equal((0, 0), (named, unnamed));
        Assert.Contains("  acme_switches:", output, StringComparison.Ordinal);
        Assert.Contains("  acme:", fallback, StringComparison.Ordinal);
    }

    /// <summary>The commands that read the configuration's tree say they need one, naming <c>--config</c>.</summary>
    [Theory]
    [InlineData("identify")]
    [InlineData("neighbors", "acme")]
    [InlineData("links")]
    [InlineData("watch")]
    public async Task A_tree_command_without_a_configuration_says_it_needs_one(params string[] args)
    {
        (int code, string output, string error) = await Cli.RunAsync(args);

        Assert.Equal(2, code);
        Assert.Equal("", output);
        Assert.Contains($"{args[0]} reads the configuration's tree; give it with --config", error, StringComparison.Ordinal);
    }

    /// <summary><c>export</c> with no configuration needs a target to walk.</summary>
    [Fact]
    public async Task Export_without_a_configuration_needs_a_target()
    {
        (int code, _, string error) = await Cli.RunAsync("export");

        Assert.Equal(2, code);
        Assert.Contains("--config", error, StringComparison.Ordinal);
    }

    /// <summary>A configuration that does not exist is the command's fault, naming the file.</summary>
    [Fact]
    public async Task A_configuration_that_does_not_exist_is_a_usage_error()
    {
        string missing = Path.Combine(_folder, "missing.yaml");

        (int code, _, string error) = await Cli.RunAsync("get", "core-1", "sysName.0", "--config", missing);

        Assert.Equal(2, code);
        Assert.Contains(missing, error, StringComparison.Ordinal);
    }

    /// <summary>
    /// <b>With a configuration, a host name resolves too</b> (H6): a configuration target whose address is a name, and an address
    /// given beside the configuration that names no target in it — read through the SDK's channel factory, as the module
    /// reads one, so the configuration is the context and the address is the device.
    /// </summary>
    [Theory]
    [InlineData("get", "sysName.0", "sysName = core-1")]
    [InlineData("walk", "system", "sysName = core-1")]
    [InlineData("table", "ifTable", "eth0")]
    [InlineData("export", "system", "zabbix_export")]
    public async Task With_a_configuration_a_host_name_resolves(string verb, string what, string expected)
    {
        string configuration = Configuration(".yaml");
        List<string> targets = ["by-name", $"localhost:{_device.EndPoint.Port}"];

        ISnmpListener? six = null;
        if (System.Net.Sockets.Socket.OSSupportsIPv6)
        {
            try { six = SnmpVariableSet.From(new SnmpV2Mib.SystemGroup { SysName = "core-1" }).With(SnmpVariableSet.From([new IfMib.IfEntry { Index = Oid.Parse("1"), IfIndex = 1, IfDescr = "eth0" }])).Serve(new System.Net.IPEndPoint(System.Net.IPAddress.IPv6Loopback, 0)); }
            catch (System.Net.Sockets.SocketException) { /* no IPv6 loopback here; the other forms still run */ }
        }

        if (six is not null) targets.Add($"[::1]:{six.EndPoint.Port}");
        try
        {
            foreach (string target in targets)
            {
                (int code, string output, string error) = await Cli.RunAsync(verb, target, what, "--config", configuration);

                Assert.True(code == 0, $"{verb} {target}: exit {code}: {error}");
                Assert.Equal("", error);
                Assert.Contains(expected, output, StringComparison.Ordinal);
            }
        }
        finally
        {
            if (six is not null) await six.DisposeAsync();
        }
    }

    /// <summary>
    /// A word that is neither in the configuration nor a host that resolves is the command's fault (2), and the error
    /// says both halves, so the operator knows which was meant.
    /// </summary>
    [Theory]
    [InlineData("get", "sysName.0")]
    [InlineData("walk", "system")]
    [InlineData("table", "ifTable")]
    [InlineData("export", "system")]
    public async Task With_a_configuration_an_unknown_host_name_exits_two(string verb, string what)
    {
        (int code, string output, string error) = await Cli.RunAsync(verb, "no-such-host.invalid", what, "--config", Configuration(".yaml"));

        Assert.Equal(2, code);
        Assert.Equal("", output);
        Assert.Contains("'no-such-host.invalid' is not a target, an environment or a scope path", error, StringComparison.Ordinal);
        Assert.Contains("could not resolve host 'no-such-host.invalid'", error, StringComparison.Ordinal);
    }

    /// <summary>A name no loaded MIB defines is the command's fault through a configuration, as without one (M11b).</summary>
    [Theory]
    [InlineData("get", "thereIsNoSuchObject.0")]
    [InlineData("walk", "thereIsNoSuchObject")]
    [InlineData("table", "thereIsNoSuchTable")]
    public async Task With_a_configuration_an_unknown_object_name_exits_two(string verb, string name)
    {
        (int code, _, string error) = await Cli.RunAsync(verb, "core-1", name, "--config", Configuration(".yaml"));

        Assert.Equal(2, code);
        Assert.Contains(name, error, StringComparison.Ordinal);
    }

    /// <summary>
    /// <b><c>neighbors &lt;target&gt;</c> prints the target's LLDP neighbours</b> (M11a) — the port, who, their
    /// port and how they are managed, as <c>Get-SnmpNeighbor</c> returns them; a scope prints each target's,
    /// under its name.
    /// </summary>
    [Fact]
    public async Task Neighbors_of_a_target_prints_who_is_on_each_port()
    {
        string configuration = Configuration(".yaml");

        (int code, string output, string error) = await Cli.RunAsync("neighbors", "core-1", "--config", configuration);

        Assert.Equal("", error);
        Assert.Equal(0, code);
        Assert.Contains("core-2", output, StringComparison.Ordinal);
        Assert.Contains("Gi1/0/24", output, StringComparison.Ordinal);
        Assert.Contains("10.40.0.2", output, StringComparison.Ordinal);

        (code, output, _) = await Cli.RunAsync("neighbors", "acme/hq", "--config", configuration);
        Assert.Equal(0, code);
        Assert.Contains("core-2", output, StringComparison.Ordinal);
    }

    /// <summary>
    /// <b><c>routing &lt;target&gt;</c> prints who the router talks routing to</b>, as <c>Get-SnmpRoutingNeighbor</c>
    /// returns them: the protocol, the neighbour's router id, its address, the state and a BGP peer's AS; <c>--protocol</c>
    /// reads one, and a word that is not one is a usage error naming the three.
    /// </summary>
    [Fact]
    public async Task Routing_of_a_target_prints_its_routing_neighbours()
    {
        await using ISnmpListener router = SnmpVariableSet.From(new SnmpV2Mib.SystemGroup { SysDescr = "a served router", SysName = "edge-1", SysObjectID = Oid.Parse("1.3.6.1.4.1.8072.3.2.10"), SysUpTime = TimeSpan.FromMinutes(1) })
            .With(SnmpVariableSet.From([new OspfMib.OspfNbrEntry { Index = Oid.Parse("10.40.0.2.0"), OspfNbrIpAddr = System.Net.IPAddress.Parse("10.40.0.2"), OspfNbrRtrId = System.Net.IPAddress.Parse("10.255.0.2"), OspfNbrState = OspfMib.OspfNbrStateValue.Full }]))
            .With(SnmpVariableSet.From([new Bgp4Mib.BgpPeerEntry { Index = Oid.Parse("192.0.2.1"), BgpPeerIdentifier = System.Net.IPAddress.Parse("192.0.2.1"), BgpPeerState = Bgp4Mib.BgpPeerStateValue.Established, BgpPeerRemoteAddr = System.Net.IPAddress.Parse("192.0.2.1"), BgpPeerRemoteAs = 64500 }]))
            .Serve();
        string path = Path.Combine(_folder, "routing.yaml");
        File.WriteAllText(path, $$"""
            Fathom:
              Environments:
                acme:
                  Targets:
                    - { Name: edge-1, Address: "127.0.0.1:{{router.EndPoint.Port}}" }
            """);

        (int code, string output, string error) = await Cli.RunAsync("routing", "edge-1", "--config", path);

        Assert.Equal("", error);
        Assert.Equal(0, code);
        Assert.Contains("ospf\t10.255.0.2\t10.40.0.2\tfull", output, StringComparison.Ordinal);
        Assert.Contains("bgp\t192.0.2.1\t192.0.2.1\testablished\tAS 64500", output, StringComparison.Ordinal);

        (code, output, _) = await Cli.RunAsync("routing", "edge-1", "--protocol", "BGP", "--output", "csv", "--config", path);
        Assert.Equal(0, code);
        Assert.Equal(["target,protocol,neighbor,address,state,up,remote_as", "edge-1,bgp,192.0.2.1,192.0.2.1,established,true,64500"], output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

        // As JSON, the values as they are: up a boolean, the AS a number, what an OSPF neighbour has no AS for null.
        (code, output, _) = await Cli.RunAsync("routing", "edge-1", "--output", "json", "--config", path);
        Assert.Equal(0, code);
        using (System.Text.Json.JsonDocument json = System.Text.Json.JsonDocument.Parse(output))
        {
            System.Text.Json.JsonElement ospf = json.RootElement[0], bgp = json.RootElement[1];
            Assert.Equal(System.Text.Json.JsonValueKind.True, ospf.GetProperty("up").ValueKind);
            Assert.Equal(System.Text.Json.JsonValueKind.Null, ospf.GetProperty("remote_as").ValueKind);
            Assert.Equal(64500, bgp.GetProperty("remote_as").GetInt64());
        }

        (code, _, error) = await Cli.RunAsync("routing", "edge-1", "--protocol", "eigrp", "--config", path);
        Assert.Equal(2, code);
        Assert.Contains("--protocol takes ospf, bgp or isis, not 'eigrp'", error, StringComparison.Ordinal);
    }

    /// <summary>
    /// <c>get</c> over a scope with a dark device prints what answered, names the dark one on stderr and exits 1: the
    /// read goes on past the device that failed, where it used to end on it, and the failure is never printed as a value
    /// (PHILOSOPHY-APPLIED §7.3).
    /// </summary>
    [Fact]
    public async Task Get_over_a_scope_prints_what_answered_and_names_what_did_not()
    {
        string path = Path.Combine(_folder, "dark-get.yaml");
        File.WriteAllText(path, $$"""
            Fathom:
              Environments:
                acme:
                  Targets:
                    - { Name: core-1, Address: "127.0.0.1:{{_device.EndPoint.Port}}" }
                    - { Name: dark-1, Address: "127.0.0.1:9", Channel: { Timeout: 00:00:00.5, Retries: 0 } }
            """);

        (int code, string output, string error) = await Cli.RunAsync("get", "acme", "sysName.0", "--config", path);

        Assert.Equal(6, code);
        Assert.Contains("core-1\t", output, StringComparison.Ordinal);
        Assert.DoesNotContain("dark-1", output, StringComparison.Ordinal);
        Assert.Contains("dark-1", error, StringComparison.Ordinal);
    }

    /// <summary>
    /// <c>get --next</c> over a scope answers as <c>get</c> does: a dark device first in the scope is named on stderr, the
    /// rest answer, and the code is the partial one, where the GETNEXT loop used to end on the first device that failed.
    /// </summary>
    [Fact]
    public async Task Get_next_over_a_scope_prints_what_answered_and_names_what_did_not()
    {
        string path = Path.Combine(_folder, "dark-next.yaml");
        File.WriteAllText(path, $$"""
            Fathom:
              Environments:
                acme:
                  Targets:
                    - { Name: dark-1, Address: "127.0.0.1:9", Channel: { Timeout: 00:00:00.5, Retries: 0 } }
                    - { Name: core-1, Address: "127.0.0.1:{{_device.EndPoint.Port}}" }
            """);

        (int code, string output, string error) = await Cli.RunAsync("get", "acme", "sysName.0", "--next", "--config", path);

        Assert.Equal(6, code);
        Assert.Contains("core-1\t", output, StringComparison.Ordinal);
        Assert.DoesNotContain("dark-1", output, StringComparison.Ordinal);
        Assert.Contains("dark-1", error, StringComparison.Ordinal);
    }

    /// <summary>
    /// <c>walk --page-size</c> over a scope is the same read as <c>walk</c>, on channels minted with the page size: a dark
    /// device first in the scope is named on stderr, and what the rest answered is printed, where the walk used to end on it.
    /// </summary>
    [Fact]
    public async Task Walk_with_a_page_size_over_a_scope_prints_what_answered_and_names_what_did_not()
    {
        string path = Path.Combine(_folder, "dark-walk.yaml");
        File.WriteAllText(path, $$"""
            Fathom:
              Environments:
                acme:
                  Targets:
                    - { Name: dark-1, Address: "127.0.0.1:9", Channel: { Timeout: 00:00:00.5, Retries: 0 } }
                    - { Name: core-1, Address: "127.0.0.1:{{_device.EndPoint.Port}}" }
            """);

        (int code, string output, string error) = await Cli.RunAsync("walk", "acme", "system", "--page-size", "2", "--config", path);

        Assert.Equal(6, code);
        Assert.Contains("core-1\tsysName = ", output, StringComparison.Ordinal);
        Assert.DoesNotContain("dark-1", output, StringComparison.Ordinal);
        Assert.Contains("dark-1", error, StringComparison.Ordinal);
    }

    /// <summary>
    /// <c>identify</c> over a device that did not answer reports it and exits with the partial code (M11b), as
    /// <c>get</c> does: a script that identifies before it acts must be able to tell that one of the devices is dark.
    /// </summary>
    [Fact]
    public async Task Identify_exits_partial_when_a_device_did_not_answer()
    {
        string path = Path.Combine(_folder, "dark.yaml");
        File.WriteAllText(path, $$"""
            Fathom:
              Environments:
                acme:
                  Targets:
                    - { Name: core-1, Address: "127.0.0.1:{{_device.EndPoint.Port}}" }
                    - { Name: dark-1, Address: "127.0.0.1:9", Channel: { Timeout: 00:00:00.5, Retries: 0 } }
            """);

        (int code, string output, string error) = await Cli.RunAsync("identify", "--config", path);

        Assert.Equal(6, code);
        Assert.Contains("dark-1\tdid not answer", output, StringComparison.Ordinal);
        Assert.Contains("core-1\t", output, StringComparison.Ordinal);
        Assert.Contains("dark-1", error, StringComparison.Ordinal);
    }
    /// <summary>
    /// <b>A rule shows (M3).</b> <c>fathom watch --config</c> prints samples on stdout and the context's log on
    /// stderr, through the framework's console provider -- so a rule that matches is a line an operator sees,
    /// and a pipe of the samples stays clean. Run as the binary, because stderr is the process's.
    /// </summary>
    [Fact]
    public async Task Watch_prints_a_rule_that_fires_on_stderr_and_the_samples_on_stdout()
    {
        string path = Path.Combine(_folder, "ruled.yaml");
        File.WriteAllText(path, $$"""
            Fathom:
              Environments:
                acme:
                  Targets:
                    - { Name: core-1, Address: "127.0.0.1:{{_device.EndPoint.Port}}", Community: s3cret-community-0815 }
              Watches:
                system: { Objects: [ sysName.0 ], Interval: 00:00:01, Rules: [ { When: 'Object.Name == "sysName.0"', Level: Warning, Message: RULE-FIRED sysName seen } ] }
            """);

        (string output, string error) = await RunBinaryUntilAsync("RULE-FIRED", "sysName = core-1", "watch", "--config", path);

        Assert.Contains("RULE-FIRED sysName seen: acme/", error, StringComparison.Ordinal);
        Assert.Contains("core-1\tsysName = core-1", output, StringComparison.Ordinal);
        Assert.DoesNotContain("RULE-FIRED", output, StringComparison.Ordinal);
    }

    /// <summary>
    /// <b>A read's own outcome is said once.</b> The wire, the read's span and the resilience pipeline's telemetry
    /// are what the command already reports -- its output, or its <c>fathom:</c> error -- so the console stays
    /// quiet about them, as the module's provider is; a successful read writes nothing to stderr.
    /// </summary>
    [Fact]
    public async Task A_read_that_answers_writes_nothing_to_stderr()
    {
        (string output, string error) = await RunBinaryUntilAsync(null, null, "get", $"127.0.0.1:{_device.EndPoint.Port}", "sysName.0");

        Assert.Equal("sysName = core-1", output.Trim());
        Assert.Equal("", error.Trim());
    }

    /// <summary>Identifying a target logs it -- as structured state, which the context redacts -- and its community never reaches stderr.</summary>
    [Fact]
    public async Task Identify_logs_the_target_with_its_community_erased()
    {
        const string Secret = "s3cret-community-0815";
        string path = Path.Combine(_folder, "secret.yaml");
        File.WriteAllText(path, $$"""
            Fathom:
              Environments:
                acme:
                  Targets:
                    - { Name: core-1, Address: "127.0.0.1:{{_device.EndPoint.Port}}", Community: {{Secret}} }
            """);

        (string output, string error) = await RunBinaryUntilAsync(null, null, "identify", "--config", path);

        Assert.Contains("core-1", output, StringComparison.Ordinal);
        Assert.Contains("[1020]", error, StringComparison.Ordinal);                // Identified: the target, logged as structured state
        Assert.DoesNotContain(Secret, error, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, output, StringComparison.Ordinal);
    }

    /// <summary>
    /// Run the built <c>fathom</c> as its own process, until it exits or <paramref name="until"/> shows on
    /// stderr -- and <paramref name="untilOutput"/> on stdout, when given -- (then stopped), and return what it
    /// wrote to each stream. Both, because the two streams arrive independently: stopping at the first sign on
    /// stderr lost a sample still on its way through stdout (seen on Windows).
    /// </summary>
    private static async Task<(string Out, string Error)> RunBinaryUntilAsync(string? until, string? untilOutput, params string[] args)
    {
        string dotnet = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host ? host : "dotnet";
        var start = new System.Diagnostics.ProcessStartInfo(dotnet) { RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "fathom.dll"));
        foreach (string arg in args) start.ArgumentList.Add(arg);
        using var process = System.Diagnostics.Process.Start(start)!;
        var output = new System.Text.StringBuilder();
        var error = new System.Text.StringBuilder();
        var seen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var printed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (untilOutput is null) printed.TrySetResult();
        process.OutputDataReceived += (_, e) =>
        {
            lock (output) output.AppendLine(e.Data);
            if (untilOutput is not null && e.Data?.Contains(untilOutput, StringComparison.Ordinal) == true) printed.TrySetResult();
        };
        process.ErrorDataReceived += (_, e) =>
        {
            lock (error) error.AppendLine(e.Data);
            if (until is not null && e.Data?.Contains(until, StringComparison.Ordinal) == true) seen.TrySetResult();
        };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            await (until is null ? process.WaitForExitAsync(timeout.Token) : Task.WhenAll(seen.Task, printed.Task).WaitAsync(timeout.Token));
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None);
        }

        lock (output) lock (error) return (output.ToString(), error.ToString());
    }
}
