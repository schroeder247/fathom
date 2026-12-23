// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A device recorded and played back</b> in snmpsim's <c>.snmprec</c>: every type survives the round trip, a file
/// snmpsim or LibreNMS wrote reads as the variables it holds, and a recording served answers as the device did.
/// </summary>
public sealed class RecordingTests
{
    private static SnmpVariableSet EveryType() => SnmpVariableSet.From(
    [
        new Varbind(Oid.Parse("1.3.6.1.2.1.1.1.0"), SnmpValue.OctetString("Acme switch | rev B"u8.ToArray())),
        new Varbind(Oid.Parse("1.3.6.1.2.1.1.2.0"), SnmpValue.ObjectIdentifier(Oid.Parse("1.3.6.1.4.1.9999.1"))),
        new Varbind(Oid.Parse("1.3.6.1.2.1.1.3.0"), SnmpValue.TimeTicks(4242)),
        new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.6.1"), SnmpValue.OctetString([0x00, 0x1b, 0x21, 0x3c, 0x4d, 0x5e])),
        new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.7.1"), SnmpValue.Integer(-3)),
        new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.10.1"), SnmpValue.Counter32(4_000_000_000)),
        new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.5.1"), SnmpValue.Gauge32(1_000_000_000)),
        new Varbind(Oid.Parse("1.3.6.1.2.1.4.20.1.1.10.0.0.1"), SnmpValue.IpAddress(IPAddress.Parse("10.0.0.1"))),
        new Varbind(Oid.Parse("1.3.6.1.2.1.31.1.1.1.6.1"), SnmpValue.Counter64(18_000_000_000_000_000_000)),
        new Varbind(Oid.Parse("1.3.6.1.4.1.9999.2.0"), SnmpValue.Opaque([0x9f, 0x78, 0x04, 0x3f, 0x80, 0x00, 0x00])),
    ]);

    [Fact]
    public void Every_type_survives_a_round_trip_in_oid_order()
    {
        var text = new StringWriter();
        EveryType().WriteSnmprec(text);
        string[] lines = text.ToString().TrimEnd('\n').Split('\n');

        SnmpVariableSet read = SnmpRecording.ReadSnmprec(new StringReader(text.ToString()));

        Assert.Equal(EveryType().Select(pair => (pair.Key, pair.Value)).OrderBy(pair => pair.Key), read.Select(pair => (pair.Key, pair.Value)).OrderBy(pair => pair.Key));
        Assert.Equal("1.3.6.1.2.1.1.1.0|4|Acme switch | rev B", lines[0]);                           // text stays text, a | in it included
        Assert.Contains("1.3.6.1.2.1.2.2.1.6.1|4x|001b213c4d5e", lines);                               // bytes that are not text are hex
        Assert.Equal(lines.Order(StringComparer.Ordinal).Count(), lines.Length);
        Assert.True(lines.Select(line => Oid.Parse(line.Split('|')[0])).SequenceEqual(lines.Select(line => Oid.Parse(line.Split('|')[0])).Order()));
    }

    [Fact]
    public void A_recording_as_snmpsim_writes_it_reads_as_the_variables_it_holds()
    {
        const string Recorded = """
            # recorded by snmprec
            .1.3.6.1.2.1.1.1.0|4|Linux edge-1 5.15.0
            1.3.6.1.2.1.1.3.0|67|123456
            1.3.6.1.2.1.1.5.0|4x|656467652d31
            1.3.6.1.2.1.2.2.1.10.2|65|987654
            """;

        SnmpVariableSet read = SnmpRecording.ReadSnmprec(new StringReader(Recorded));

        Assert.Equal(4, read.Count);
        Assert.Equal("Linux edge-1 5.15.0", read.Get<string>("sysDescr.0"));
        Assert.Equal("edge-1", read.Get<string>("sysName.0"));
        Assert.Equal(TimeSpan.FromSeconds(1234.56), read.Get<TimeSpan>("sysUpTime.0"));
    }

    /// <summary>A recording says each object once; one said again is refused naming both lines (beta PSB-009).</summary>
    [Fact]
    public void An_object_recorded_twice_is_refused_naming_both_lines()
    {
        FormatException refused = Assert.Throws<FormatException>(() => SnmpRecording.ReadSnmprec(new StringReader("1.3.6.1.2.1.1.5.0|4|a\n1.3.6.1.2.1.1.6.0|4|b\n.1.3.6.1.2.1.1.5.0|4|c\n")));

        Assert.Contains("line 3", refused.Message, StringComparison.Ordinal);
        Assert.Contains("line 1", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_variation_module_is_refused_naming_its_line()
    {
        FormatException refused = Assert.Throws<FormatException>(() => SnmpRecording.ReadSnmprec(new StringReader("1.3.6.1.2.1.1.3.0|67|1\n1.3.6.1.2.1.2.2.1.10.1|65:numeric|rate=10\n")));

        Assert.Contains("line 2", refused.Message, StringComparison.Ordinal);
        Assert.Contains("variation module", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A recording is read through the same bounds a datagram is: an INTEGER is Integer32 (RFC 2578 §7.1.1) and an
    /// IpAddress four octets (§7.1.5). A line outside them would otherwise be served to a manager as a value no
    /// decoder accepts.
    /// </summary>
    [Theory]
    [InlineData("1.3.6.1.2.1.2.2.1.7.1|2|5000000000")]
    [InlineData("1.3.6.1.2.1.4.20.1.1.10.0.0.1|64x|0a00000109")]
    [InlineData("1.3.6.1.2.1.4.20.1.1.10.0.0.1|64x|00000000000000000000000000000001")]
    [InlineData("1.3.6.1.2.1.4.20.1.1.10.0.0.1|64|::1")]
    public void A_value_outside_its_syntax_is_refused_naming_its_line(string line)
    {
        FormatException refused = Assert.Throws<FormatException>(() => SnmpRecording.ReadSnmprec(new StringReader("1.3.6.1.2.1.1.3.0|67|1\n" + line + "\n")));

        Assert.Contains("line 2", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_recording_served_answers_as_the_device_did()
    {
        string path = Path.Combine(Directory.CreateTempSubdirectory("fathom-snmprec-").FullName, "device.snmprec");
        EveryType().SaveSnmprec(path);

        await using ISnmpListener served = SnmpRecording.LoadSnmprec(path).Serve(community: "public");
        await using var exchange = new UdpSnmpExchange();
        await using var channel = new SnmpChannel(new SnmpTarget { Name = "recorded", EndPoint = served.EndPoint, Community = "public", Timeout = TimeSpan.FromSeconds(10) }, exchange, new BerSnmpCodec());
        var walked = new List<SnmpVariableSample>();
        await foreach (SnmpVariableSample sample in channel.WalkAsync(SnmpMib.Default.Reference("1.3.6.1"))) walked.Add(sample);

        Assert.Equal(EveryType().Count, walked.Count);
        Assert.Equal("Acme switch | rev B", walked[0].Value.As<string>());
    }
}
