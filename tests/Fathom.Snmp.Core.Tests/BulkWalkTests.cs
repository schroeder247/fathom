// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A walk is a few round trips, not one per object.</b> v2c walks with GETBULK (RFC 3416 §4.2.3) and asks
/// for a batch of successors each time; v1 has only GETNEXT and walks one object at a time. Same samples,
/// same order, same three ends.
/// </summary>
public sealed class BulkWalkTests
{
    private sealed class Counting(ISnmpExchange inner) : ISnmpExchange
    {
        public int Exchanges;

        public ValueTask<ReadOnlyMemory<byte>> ExchangeAsync(ReadOnlyMemory<byte> request, int requestId, IPEndPoint target, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Exchanges);
            return inner.ExchangeAsync(request, requestId, target, timeout, cancellationToken);
        }

        public ValueTask SendAsync(ReadOnlyMemory<byte> datagram, IPEndPoint target, CancellationToken cancellationToken = default) => inner.SendAsync(datagram, target, cancellationToken);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static ISnmpListener Serve(int rows)
    {
        var varbinds = new List<Varbind> { new(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("bulk"u8.ToArray())) };
        for (int i = 1; i <= rows; i++) varbinds.Add(new Varbind(Oid.Parse($"1.3.6.1.2.1.2.2.1.2.{i}"), SnmpValue.OctetString(System.Text.Encoding.ASCII.GetBytes($"eth{i}"))));
        varbinds.Add(new Varbind(Oid.Parse("1.3.6.1.2.1.2.2.1.3.1"), SnmpValue.Integer(6)));           // the next column: where the walk must stop
        return SnmpVariableSet.From(varbinds, SnmpMib.Default).Serve();
    }

    [Theory]
    [InlineData(SnmpVersion.V2c, 60, 3)]                                                              // 60 rows in batches of 25: three round trips
    [InlineData(SnmpVersion.V1, 60, 61)]                                                              // one per object, and one to learn the end
    public async Task A_walk_costs_as_many_round_trips_as_the_version_allows(SnmpVersion version, int rows, int expectedExchanges)
    {
        await using ISnmpListener device = Serve(rows);
        await using var exchange = new UdpSnmpExchange();
        var counting = new Counting(exchange);
        var target = new SnmpTarget { Name = "bulk", EndPoint = device.EndPoint, Version = version, Retries = 0 };
        await using var channel = new SnmpChannel(target, counting, new BerSnmpCodec());

        var walked = new List<SnmpVariableSample>();
        await foreach (SnmpVariableSample sample in channel.WalkAsync(SnmpMib.Default.Reference("ifDescr"))) walked.Add(sample);

        Assert.Equal(rows, walked.Count);
        Assert.Equal("eth1", walked[0].Value.As<string>());
        Assert.Equal($"eth{rows}", walked[^1].Value.As<string>());
        Assert.Equal(expectedExchanges, counting.Exchanges);
    }
}
