// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Net;
using System.Text.RegularExpressions;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>What is published is what is there.</b> The reference page's table of spans and instruments is held to the constants,
/// both ways, and the SNMP spans' constants to what a run over the loopback emits.
/// </summary>
public sealed partial class TelemetryCatalogueTests
{
    private static string[] Names(Type names, bool spans) =>
        [.. names.GetFields()
            .Where(field => field.IsLiteral && field.Name is not (nameof(FathomTelemetryNames.All) or nameof(SnmpAgentXTelemetryNames.MeterName)))
            .Where(field => !field.Name.StartsWith("Tag", StringComparison.Ordinal) && !field.Name.StartsWith("Event", StringComparison.Ordinal))
            .Where(field => field.Name.StartsWith("Span", StringComparison.Ordinal) == spans)
            .Select(field => (string)field.GetRawConstantValue()!)
            .Order(StringComparer.Ordinal)];

    /// <summary>The reference page's table lists every span and every instrument, and nothing else.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_reference_page_lists_exactly_the_spans_and_instruments_there_are(bool spans)
    {
        string page = File.ReadAllText(Path.Combine(Repository.Root, "docfx", "articles", "reference", "diagnostics.md"));
        string[][] rows = [.. page.Split('\n').Where(line => line.StartsWith("| `Fathom.Snmp.", StringComparison.Ordinal)).Select(line => line.Split('|'))];

        // A name in brackets is a tag the span carries, not a span.
        string[] listed = [.. rows.SelectMany(row => Name().Matches(Aside().Replace(row[spans ? 2 : 3], "")).Select(match => match.Groups[1].Value)).Order(StringComparer.Ordinal)];

        Assert.Equal([.. Names(typeof(FathomTelemetryNames), spans).Concat(Names(typeof(SnmpAgentXTelemetryNames), spans)).Order(StringComparer.Ordinal)], listed);
    }

    /// <summary>The monitoring guide's table describes every instrument once.</summary>
    [Fact]
    public void The_monitoring_guide_describes_every_instrument()
    {
        string page = File.ReadAllText(Path.Combine(Repository.Root, "docfx", "articles", "how-to", "monitor-fathom.md"));

        string[] described = [.. Row().Matches(page).Select(match => match.Groups[1].Value).Order(StringComparer.Ordinal)];

        Assert.Equal([.. Names(typeof(FathomTelemetryNames), spans: false).Concat(Names(typeof(SnmpAgentXTelemetryNames), spans: false)).Order(StringComparer.Ordinal)], described);
    }

    /// <summary>Every SNMP span there is a name for is emitted by a manager, an agent and a receiver doing what they do, and no other.</summary>
    [Fact]
    public async Task A_run_over_the_loopback_emits_every_snmp_span_there_is_a_name_for()
    {
        CancellationToken cancelled = TestContext.Current.CancellationToken;
        var heard = new System.Collections.Concurrent.ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name is FathomTracing.SourceName or FathomTracing.SessionsSourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity => heard.TryAdd(activity.OperationName, 0),
        };
        ActivitySource.AddActivityListener(listener);
        Oid system = Oid.Parse("1.3.6.1.2.1.1"), name = system.Append(5).Append(0);
        var agent = new SnmpAgent(SnmpVariableSet.From([new Varbind(name, SnmpValue.OctetString("core-1"))], SnmpMib.Default), community: "public");
        UsmUser ops = new() { UserName = "ops" };
        await using var device = new UdpSnmpListener(agent, new IPEndPoint(IPAddress.Loopback, 0), usm: new UsmEngine(SnmpEngineIdentity.Create(99999).EngineId.ToArray(), [ops], engineBoots: 1));
        await using var stream = new TcpSnmpListener(agent, new IPEndPoint(IPAddress.Loopback, 0));
        await using var receiver = new UdpSnmpNotificationReceiver(new IPEndPoint(IPAddress.Loopback, 0));
        await using var engine = new SnmpEngine();
        await using var tcp = new TcpSnmpExchange();

        await using ISnmpChannel v3 = engine.CreateChannel(new SnmpTarget { Name = "v3", EndPoint = device.EndPoint, Version = SnmpVersion.V3, User = ops });
        await v3.GetAsync([name], cancelled).CountAsync(cancelled);
        var overTcp = new SnmpTarget { Name = "tcp", EndPoint = stream.EndPoint };
        await using var channel = new SnmpChannel(overTcp, tcp, new BerSnmpCodec());
        await channel.GetNextAsync([system], cancelled).CountAsync(cancelled);
        await channel.GetBulkAsync([system], 0, 5, cancelled).CountAsync(cancelled);
        await channel.WalkAsync(system, cancelled).CountAsync(cancelled);
        await Assert.ThrowsAsync<SnmpErrorException>(async () => await channel.SetAsync([new Varbind(name, SnmpValue.OctetString("x"))], cancelled).CountAsync(cancelled));
        var sender = new SnmpNotificationSender(engine.Exchange, new BerSnmpCodec(), RandomRequestIds.Shared, new SnmpTarget { Name = "nms", EndPoint = receiver.EndPoint });
        await SnmpNotifications.Trap(Oid.Parse("1.3.6.1.6.3.1.1.5.3"), sender).SendAsync(cancelled);
        await SnmpNotifications.Inform(Oid.Parse("1.3.6.1.6.3.1.1.5.3"), sender).SendAsync(cancelled);

        Assert.Equal(
            Names(typeof(FathomTelemetryNames), spans: true).Where(span => span.StartsWith("SNMP ", StringComparison.Ordinal)),
            heard.Keys.Where(span => span.StartsWith("SNMP ", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
    }

    [GeneratedRegex("`([^`]+)`")]
    private static partial Regex Name();

    [GeneratedRegex(@"\([^)]*\)")]
    private static partial Regex Aside();

    [GeneratedRegex(@"^\| `((?:snmp|fathom)\.[^`]+)` \| (?:histogram|counter|gauge|up-down counter) \|", RegexOptions.Multiline)]
    private static partial Regex Row();
}
