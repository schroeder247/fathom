// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Fathom.Snmp;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;
using Xunit;
using Oid = Fathom.Snmp.Oid;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>What a device says it does not implement is never polled</b> (RFC 2580 §6.5.2.3): an object its capabilities
/// statement marks <c>not-implemented</c> leaves the target's polls, by itself, and the log says so once.
/// </summary>
public sealed class NotImplementedPollTests
{
    private static readonly SnmpObjectReference AdminStatus = SnmpObjectReference.FromString("ifAdminStatus.1");
    private static readonly SnmpObjectReference Promiscuous = SnmpObjectReference.FromString("ifPromiscuousMode.1");

    /// <summary>What the target was asked for, tick by tick.</summary>
    private sealed class Asked : ISnmpQueryable
    {
        public ConcurrentQueue<string> Names { get; } = new();

        public async IAsyncEnumerable<SnmpVariableSample> GetAsync(IReadOnlyList<SnmpObjectReference> objects, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (SnmpObjectReference reference in objects) Names.Enqueue(SnmpMib.Default.Describe(reference.Oid));
            await Task.CompletedTask;
            yield break;
        }

        public IAsyncEnumerable<SnmpVariableSample> WalkAsync(SnmpObjectReference root, CancellationToken cancellationToken = default)
            => AsyncEnumerable.Empty<SnmpVariableSample>();
    }

    private static SnmpTarget Target(params string[] notImplemented) => new()
    {
        Name = "core-1",
        EndPoint = new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 161),
        Identity = new SnmpDeviceIdentity(Oid.Parse("1.3.6.1.4.1.99999.1"), "router", null, 99999, null, [], [])
        {
            NotImplemented = ImmutableSortedSet.Create(StringComparer.Ordinal, notImplemented),
        },
    };

    [Fact]
    public async Task An_object_the_device_does_not_implement_is_left_out_of_its_polls()
    {
        var clock = new FakeTimeProvider();
        var provider = new FakeLoggerProvider();
        using var loggers = new LoggerFactory([provider]);
        var asked = new Asked();
        await using var node = new FathomTargetNode(Target("ifPromiscuousMode"), asked, clock: clock, mib: SnmpMib.Default, loggers: loggers);

        await using FathomMonitor monitor = node.Observe(new FathomPollPlan([AdminStatus, Promiscuous], TimeSpan.FromSeconds(10)));
        clock.Advance(TimeSpan.FromSeconds(10));

        Assert.True(await Eventually.TrueAsync(() => !asked.Names.IsEmpty));
        Assert.All(asked.Names, name => Assert.StartsWith("ifAdminStatus", name, StringComparison.Ordinal));
        FakeLogRecord said = Assert.Single(provider.Collector.GetSnapshot(), record => record.Id.Id == 1037);
        Assert.Contains("ifPromiscuousMode", said.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_device_that_says_nothing_is_polled_for_everything()
    {
        var clock = new FakeTimeProvider();
        var asked = new Asked();
        await using var node = new FathomTargetNode(Target(), asked, clock: clock, mib: SnmpMib.Default);

        await using FathomMonitor monitor = node.Observe(new FathomPollPlan([AdminStatus, Promiscuous], TimeSpan.FromSeconds(10)));
        clock.Advance(TimeSpan.FromSeconds(10));

        Assert.True(await Eventually.TrueAsync(() => asked.Names.Count >= 2));
        Assert.Contains(asked.Names, name => name.StartsWith("ifPromiscuousMode", StringComparison.Ordinal));
    }
}
