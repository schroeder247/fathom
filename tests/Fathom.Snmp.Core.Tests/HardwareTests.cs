// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary><b>What is on the label</b>: vendor, model, version and serial number, from ENTITY-MIB's chassis and from the description where it is all there is.</summary>
public sealed class HardwareTests
{
    private static Varbind Text(string oid, string value) => new(Oid.Parse(oid), SnmpValue.OctetString(System.Text.Encoding.ASCII.GetBytes(value)));

    private static Varbind Class(int row, int kind) => new(Oid.Parse($"1.3.6.1.2.1.47.1.1.1.1.5.{row}"), SnmpValue.Integer(kind));

    private static IEnumerable<Varbind> Label(int row, string serial, string version = "") =>
    [
        Text($"1.3.6.1.2.1.47.1.1.1.1.10.{row}", version), Text($"1.3.6.1.2.1.47.1.1.1.1.11.{row}", serial),
        Text($"1.3.6.1.2.1.47.1.1.1.1.12.{row}", "Example Systems"), Text($"1.3.6.1.2.1.47.1.1.1.1.13.{row}", "EX-2960-24 "),
    ];

    private static async Task<SnmpHardware> ReadAsync(params Varbind[] said) => await DescribedAsync("Example OS, Version 15.2(7)E8, RELEASE", said);

    private static async Task<SnmpHardware> DescribedAsync(string description, params Varbind[] said)
    {
        await using ISnmpListener device = SnmpVariableSet.From([Text("1.3.6.1.2.1.1.1.0", description), .. said]).Serve();
        await using var engine = new SnmpEngine();
        await using ISnmpChannel channel = engine.CreateChannel(new SnmpTarget { Name = "device", EndPoint = device.EndPoint });
        return await channel.HardwareAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>A power supply (6) listed before the chassis (3) has a serial number too, and it is not the device's.</summary>
    [Fact]
    public async Task The_chassis_is_the_device_whatever_is_listed_before_it()
        => Assert.Equal(new SnmpHardware("Example Systems", "EX-2960-24", "15.2(7)E8", "CHASSIS"),
            await ReadAsync([Class(1, 6), Class(2, 3), .. Label(1, "SUPPLY"), .. Label(2, "CHASSIS")]));

    [Fact]
    public async Task The_software_the_chassis_says_comes_before_the_descriptions()
        => Assert.Equal("16.9.4", (await ReadAsync([Class(1, 3), .. Label(1, "S", "16.9.4")])).Version);

    [Fact]
    public async Task A_device_without_an_ENTITY_MIB_says_its_version_and_leaves_the_rest_unsaid()
        => Assert.Equal(new SnmpHardware(null, null, "15.2(7)E8", null), await ReadAsync());

    [Theory]
    [InlineData("Arista Networks EOS version 4.28.3M running on an X", "4.28.3M")]
    [InlineData("Linux host 6.1.0-18-amd64", null)]
    [InlineData("the version number is unknown", null)]
    public async Task A_version_is_the_word_with_a_digit_after_version(string description, string? version)
        => Assert.Equal(version, (await DescribedAsync(description)).Version);
}
