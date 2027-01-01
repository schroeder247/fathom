// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Net;
using System.Text;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Integration.Tests;

/// <summary>
/// <b>net-snmp's own tools against Fathom's agent.</b> The contract facts point Fathom's manager at net-snmp's
/// agent; these point net-snmp's manager -- <c>snmpget</c>, <c>snmpgetnext</c>, <c>snmpwalk</c>,
/// <c>snmpbulkwalk</c>, <c>snmpbulkget</c>, <c>snmpset</c> -- at an agent Fathom serves, at every version and every
/// USM protocol pair, so the responder is held to the reference implementation's reading of the RFCs and not only
/// to Fathom's own.
/// </summary>
/// <remarks>
/// What only another implementation can say: that the bytes the agent writes decode, authenticate and decrypt in
/// a manager Fathom did not write; that each SMI type survives at the edge of its range; that a walk ends where
/// net-snmp expects it to; and that every refusal carries the name net-snmp prints for it. Numeric OIDs
/// throughout, since a distribution's tools often ship without the MIBs.
/// </remarks>
public sealed class NetSnmpToolsLabTests(ITestOutputHelper output) : IAsyncLifetime
{
    private const string Auth = "AuthPass2026!";
    private const string Priv = "PrivPass2026!";
    private const string SysName = ".1.3.6.1.2.1.1.5.0";
    private const string Lab = ".1.3.6.1.4.1.99999.1";
    private const int Interfaces = 40;

    // Every pair net-snmp 5.9 speaks: its name for the protocol, and Fathom's.
    private static readonly (string User, string A, AuthProtocol Auth, string X, PrivProtocol Priv)[] Pairs =
    [
        ("md5des", "MD5", AuthProtocol.HmacMd5, "DES", PrivProtocol.Des),
        ("md5aes", "MD5", AuthProtocol.HmacMd5, "AES", PrivProtocol.Aes128),
        ("shades", "SHA", AuthProtocol.HmacSha1, "DES", PrivProtocol.Des),
        ("shaaes", "SHA", AuthProtocol.HmacSha1, "AES", PrivProtocol.Aes128),
        ("sha256aes", "SHA-256", AuthProtocol.HmacSha256, "AES", PrivProtocol.Aes128),
        ("sha384aes", "SHA-384", AuthProtocol.HmacSha384, "AES", PrivProtocol.Aes128),
        ("sha512aes", "SHA-512", AuthProtocol.HmacSha512, "AES", PrivProtocol.Aes128),
        ("sha256aes192", "SHA-256", AuthProtocol.HmacSha256, "AES-192", PrivProtocol.Aes192),
        ("sha256aes256", "SHA-256", AuthProtocol.HmacSha256, "AES-256", PrivProtocol.Aes256),
        ("sha512aes256", "SHA-512", AuthProtocol.HmacSha512, "AES-256", PrivProtocol.Aes256),
        ("shaaes256", "SHA", AuthProtocol.HmacSha1, "AES-256", PrivProtocol.Aes256),
        ("md5aes256", "MD5", AuthProtocol.HmacMd5, "AES-256", PrivProtocol.Aes256),
    ];

    private ISnmpListener _agent = null!;
    private int _served;
    private int _counter64;

    private string At => $"127.0.0.1:{_agent.EndPoint.Port}";

    private static string V3(string user, string a, string x) => $"-v3 -l authPriv -u {user} -a {a} -A '{Auth}' -x {x} -X '{Priv}'";

    public ValueTask InitializeAsync()
    {
        static Varbind V(string oid, SnmpValue value) => new(Oid.Parse(oid), value);
        static SnmpValue S(string text) => SnmpValue.OctetString(Encoding.UTF8.GetBytes(text));

        var values = new List<Varbind>
        {
            V("1.3.6.1.2.1.1.1.0", S("Fathom interop agent")),
            V("1.3.6.1.2.1.1.2.0", SnmpValue.ObjectIdentifier(Oid.Parse("1.3.6.1.4.1.8072.3.2.10"))),
            V("1.3.6.1.2.1.1.3.0", SnmpValue.TimeTicks(424_242)),
            V("1.3.6.1.2.1.1.4.0", S("lab@fathom.invalid")),
            V("1.3.6.1.2.1.1.5.0", S("fathom-interop")),
            V("1.3.6.1.2.1.1.6.0", S("the workspace")),
            V("1.3.6.1.2.1.1.7.0", SnmpValue.Integer(72)),
        };
        for (int i = 1; i <= Interfaces; i++)
        {
            values.Add(V($"1.3.6.1.2.1.2.2.1.1.{i}", SnmpValue.Integer(i)));
            values.Add(V($"1.3.6.1.2.1.2.2.1.2.{i}", S($"eth{i}")));
            values.Add(V($"1.3.6.1.2.1.2.2.1.10.{i}", SnmpValue.Counter32(uint.MaxValue - (uint)i)));
            values.Add(V($"1.3.6.1.2.1.31.1.1.1.6.{i}", SnmpValue.Counter64(ulong.MaxValue - (ulong)i)));
        }

        // One of each SMI type at the edge of its range, where an off-by-one in an encoder shows.
        values.Add(V("1.3.6.1.4.1.99999.1.1.0", SnmpValue.Integer(int.MinValue)));
        values.Add(V("1.3.6.1.4.1.99999.1.2.0", SnmpValue.Gauge32(uint.MaxValue)));
        values.Add(V("1.3.6.1.4.1.99999.1.3.0", SnmpValue.Counter64(ulong.MaxValue)));
        values.Add(V("1.3.6.1.4.1.99999.1.4.0", SnmpValue.IpAddress(IPAddress.Parse("192.0.2.33"))));
        values.Add(V("1.3.6.1.4.1.99999.1.5.0", SnmpValue.OctetString([0x00, 0xFF, 0x80, 0x7F])));
        values.Add(V("1.3.6.1.4.1.99999.1.6.0", SnmpValue.OctetString([])));
        values.Add(V("1.3.6.1.4.1.99999.1.7.0", SnmpValue.ObjectIdentifier(Oid.Parse("2.999.4294967295.1"))));
        values.Add(V("1.3.6.1.4.1.99999.1.8.0", S(new string('x', 1400))));
        _served = values.Count;
        _counter64 = values.Count(value => value.Value.Type is SmiType.Counter64);

        IUsmUserStore users = UsmUsers.Inline(builder =>
        {
            foreach ((string user, _, AuthProtocol auth, _, PrivProtocol priv) in Pairs)
                builder.AddUser(user, u => u.WithAuth(auth, Auth).WithPriv(priv, Priv));
            builder.AddUser("authonly", u => u.WithAuth(AuthProtocol.HmacSha256, Auth));
            builder.AddUser("noauth");
            builder.AddUser("writer", u => u.WithAuth(AuthProtocol.HmacSha256, Auth).WithPriv(PrivProtocol.Aes128, Priv));
        });
        var agent = new SnmpAgent(SnmpVariableSet.From(values), community: "public", writeCommunity: "private", writeUsers: ["writer"]);
        _agent = new UdpSnmpListener(agent, new IPEndPoint(IPAddress.Loopback, 0), usm: new UsmEngine(SnmpEngineIdentity.Create(8072), users));
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync() => await _agent.DisposeAsync();

    [LabFact]
    public async Task Each_version_reads_and_is_told_what_is_missing_in_its_own_words()
    {
        var wrong = new List<string>();
        await Expect(wrong, "v1 get", "fathom-interop", "snmpget", $"-v1 -c public {At} {SysName}");
        await Expect(wrong, "v2c get", "fathom-interop", "snmpget", $"-v2c -c public {At} {SysName}");
        await Expect(wrong, "v2c several in one request", "fathom-interop", "snmpget", $"-v2c -c public {At} .1.3.6.1.2.1.1.3.0 {SysName} .1.3.6.1.2.1.1.7.0");
        await Expect(wrong, "a wrong community is silence", "Timeout", "snmpget", $"-v2c -c nope {At} {SysName}");
        await Expect(wrong, "v2c missing object", "No Such Object", "snmpget", $"-v2c -c public {At} .1.3.6.1.2.1.99.1.0");
        await Expect(wrong, "v2c missing instance", "No Such Instance", "snmpget", $"-v2c -c public {At} .1.3.6.1.2.1.1.5.7");
        await Expect(wrong, "v1 missing object", "noSuchName", "snmpget", $"-v1 -c public {At} .1.3.6.1.2.1.99.1.0");
        await Expect(wrong, "v1 never sees a Counter64 (RFC 3584 4.2.2.1)", "noSuchName", "snmpget", $"-v1 -c public {At} {Lab}.3.0");
        await Expect(wrong, "v2c getnext returns the successor", "the workspace", "snmpgetnext", $"-v2c -c public {At} {SysName}");
        await Expect(wrong, "v2c getnext past the end", "No more variables", "snmpgetnext", $"-v2c -c public {At} {Lab}.8.0");
        await Expect(wrong, "v1 getnext past the end", "noSuchName", "snmpgetnext", $"-v1 -c public {At} {Lab}.8.0");
        Assert.Empty(wrong);
    }

    [LabFact]
    public async Task Every_smi_type_arrives_at_the_edge_of_its_range()
    {
        var wrong = new List<string>();
        string get = $"-v2c -c public {At}";
        await Expect(wrong, "Integer32 minimum", "INTEGER: -2147483648", "snmpget", $"{get} {Lab}.1.0");
        await Expect(wrong, "Gauge32 maximum", "Gauge32: 4294967295", "snmpget", $"{get} {Lab}.2.0");
        await Expect(wrong, "Counter64 maximum", "Counter64: 18446744073709551615", "snmpget", $"{get} {Lab}.3.0");
        await Expect(wrong, "IpAddress", "IpAddress: 192.0.2.33", "snmpget", $"{get} {Lab}.4.0");
        await Expect(wrong, "octets that are not text", "Hex-STRING: 00 FF 80 7F", "snmpget", $"{get} {Lab}.5.0");
        await Expect(wrong, "an empty octet string", "\"\"", "snmpget", $"{get} {Lab}.6.0");
        await Expect(wrong, "an OID with a 32-bit arc beneath 2.999", "OID: .2.999.4294967295.1", "snmpget", $"{get} {Lab}.7.0");
        await Expect(wrong, "Counter32 one short of its wrap", "Counter32: 4294967294", "snmpget", $"{get} .1.3.6.1.2.1.2.2.1.10.1");
        await Expect(wrong, "TimeTicks", "(424242)", "snmpget", $"{get} .1.3.6.1.2.1.1.3.0");
        await Expect(wrong, "1400 octets in one response", new string('x', 1400), "snmpget", $"{get} {Lab}.8.0");
        await Expect(wrong, "a response that cannot fit is tooBig", "tooBig", "snmpget", $"{get} {Lab}.8.0 {Lab}.8.0");
        Assert.Empty(wrong);
    }

    [LabFact]
    public async Task A_walk_and_a_bulk_walk_reach_every_object_and_end()
    {
        Assert.Equal(_served, await Walked("snmpwalk", $"-v2c -c public {At} .1.3"));
        Assert.Equal(_served, await Walked("snmpbulkwalk", $"-Cr1 -v2c -c public {At} .1.3"));
        Assert.Equal(_served, await Walked("snmpbulkwalk", $"-Cr50 -v2c -c public {At} .1.3"));
        Assert.Equal(_served, await Walked("snmpbulkwalk", $"-Cr200 -v2c -c public {At} .1.3"));
        Assert.Equal(_served - _counter64, await Walked("snmpwalk", $"-v1 -c public {At} .1.3"));      // a v1 walk steps over every Counter64
        Assert.Equal(Interfaces, await Walked("snmpwalk", $"-v2c -c public {At} .1.3.6.1.2.1.2.2.1.2"));   // one column, and no further
        // One non-repeater and two repeaters three times over: 1 + 2 x 3 bindings, in the positions RFC 3416 4.2.3 gives them.
        Assert.Equal(7, await Walked("snmpbulkget", $"-Cn1 -Cr3 -v2c -c public {At} .1.3.6.1.2.1.1.4 .1.3.6.1.2.1.2.2.1.1 .1.3.6.1.2.1.2.2.1.2"));
        const int engineScalars = 4; // RFC 3411 snmpEngine group supplied by the authoritative USM engine.
        Assert.Equal(_served + engineScalars, await Walked("snmpwalk", $"{V3("sha256aes", "SHA-256", "AES")} {At} .1.3"));
        Assert.Equal(_served + engineScalars, await Walked("snmpbulkwalk", $"-Cr50 {V3("sha512aes256", "SHA-512", "AES-256")} {At} .1.3"));
    }

    [LabFact]
    public async Task A_set_is_applied_where_it_may_be_and_refused_by_name_where_it_may_not()
    {
        var wrong = new List<string>();
        const string contact = ".1.3.6.1.2.1.1.4.0";
        await Expect(wrong, "the read community cannot write", "noAccess|notWritable|authorizationError|Timeout", "snmpset", $"-v2c -c public {At} {contact} s nope");
        await Expect(wrong, "the write community writes", "ops@fathom.invalid", "snmpset", $"-v2c -c private {At} {contact} s ops@fathom.invalid");
        await Expect(wrong, "and the value is read back", "ops@fathom.invalid", "snmpget", $"-v2c -c public {At} {contact}");
        await Expect(wrong, "another type is wrongType", "wrongType", "snmpset", $"-v2c -c private {At} {contact} i 5");
        await Expect(wrong, "which a v1 manager hears as badValue (RFC 3584 4.4)", "badValue", "snmpset", $"-v1 -c private {At} {contact} i 5");
        await Expect(wrong, "a v3 user without the grant cannot write", "noAccess|notWritable|authorizationError", "snmpset", $"{V3("shaaes", "SHA", "AES")} {At} .1.3.6.1.2.1.1.6.0 s nope");
        await Expect(wrong, "the v3 write user writes", "the rack", "snmpset", $"{V3("writer", "SHA-256", "AES")} {At} .1.3.6.1.2.1.1.6.0 s 'the rack'");
        Assert.Empty(wrong);
    }

    [LabFact]
    public async Task Every_usm_protocol_pair_authenticates_and_encrypts()
    {
        var wrong = new List<string>();
        foreach ((string user, string a, _, string x, _) in Pairs)
            await Expect(wrong, $"authPriv {a}/{x}", "fathom-interop", "snmpget", $"{V3(user, a, x)} {At} {SysName}");
        Assert.Empty(wrong);
    }

    [LabFact]
    public async Task The_security_levels_are_served_and_refused_as_usm_says()
    {
        var wrong = new List<string>();
        await Expect(wrong, "authNoPriv", "fathom-interop", "snmpget", $"-v3 -l authNoPriv -u authonly -a SHA-256 -A '{Auth}' {At} {SysName}");
        await Expect(wrong, "noAuthNoPriv", "fathom-interop", "snmpget", $"-v3 -l noAuthNoPriv -u noauth {At} {SysName}");
        // A user provisioned with privacy is not served below it: the request is authentic, and refused.
        await Expect(wrong, "below the user's own level", "authorizationError", "snmpget", $"-v3 -l authNoPriv -u shaaes -a SHA -A '{Auth}' {At} {SysName}");
        await Expect(wrong, "a wrong authentication passphrase", "Authentication failure", "snmpget", $"-v3 -l authPriv -u shaaes -a SHA -A 'WrongPass2026!' -x AES -X '{Priv}' {At} {SysName}");
        await Expect(wrong, "an unknown user", "Unknown user name", "snmpget", $"{V3("nobody", "SHA", "AES")} {At} {SysName}");
        await Expect(wrong, "privacy asked of a user that has none", "Unsupported security level", "snmpget", $"-v3 -l authPriv -u authonly -a SHA-256 -A '{Auth}' -x AES -X '{Priv}' {At} {SysName}");
        Assert.Empty(wrong);
    }

    // One tool run, held to the text net-snmp prints for the outcome; a miss is collected with what was printed
    // instead, so one run of a fact names every case that failed rather than the first.
    private async Task Expect(List<string> wrong, string what, string expected, string tool, string arguments)
    {
        string printed = await RunAsync(tool, $"-On -t 2 -r 1 {arguments}");
        bool matched = expected.Split('|').Any(alternative => printed.Contains(alternative, StringComparison.Ordinal));
        output.WriteLine($"{(matched ? "ok  " : "FAIL")} {what}");
        if (!matched) wrong.Add($"{what}: expected '{expected}' from {tool} {arguments}, which printed: {printed.Trim()}");
    }

    // How many objects a walk printed: a line per binding, less the line net-snmp adds when a walk runs off the end of the MIB.
    private static async Task<int> Walked(string tool, string arguments)
        => (await RunAsync(tool, $"-On -t 2 -r 1 {arguments}")).Split('\n')
            .Count(line => line.StartsWith('.') && line.Contains(" = ", StringComparison.Ordinal) && !line.Contains("No more variables", StringComparison.Ordinal));

    private static async Task<string> RunAsync(string tool, string arguments)
    {
        using var process = Process.Start(new ProcessStartInfo("/bin/sh", ["-c", $"{tool} {arguments} 2>&1"]) { RedirectStandardOutput = true })!;
        string printed = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        return printed;
    }
}
