// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Formats.Asn1;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Fathom.Asn;
using Fathom.Snmp;
using Xunit;
using Oid = Fathom.Snmp.Oid;

namespace Fathom.AgentX.Tests;

/// <summary>Cross-layer regression tests for SNMP operations, wire boundaries and AgentX transactions.</summary>
public sealed class StandardsReviewTests
{
    private static readonly Oid Name = Oid.Parse("1.3.6.1.2.1.1.5.0");
    private static readonly Oid Location = Oid.Parse("1.3.6.1.2.1.1.6.0");
    private static readonly Oid Serial = Oid.Parse("1.3.6.1.6.3.1.1.6.1.0");
    private static readonly Oid Entry = Oid.Parse("1.3.6.1.6.3.12.1.2.1");
    private static readonly Oid Lab = Oid.Parse("108.97.98"); // IMPLIED snmpTargetAddrName, RFC 3413
    private static readonly Oid Status = Entry.Append(9).Concat(Lab);
    private static readonly Oid Storage = Entry.Append(8).Concat(Lab);
    private static readonly Oid Address = Entry.Append(3).Concat(Lab);
    private static readonly Oid Retries = Entry.Append(5).Concat(Lab);
    private static readonly SnmpRequestContext Writer = new() { SecurityModel = 2, SecurityName = "lab" };

    private static Varbind Number(Oid oid, int value) => new(oid, SnmpValue.Integer(value));
    private static Varbind Text(Oid oid, string value) => new(oid, SnmpValue.OctetString(value));

    private static SnmpAgent Agent(params Varbind[] extra) => new(SnmpVariableSet.From(
        [Text(Name, "old"), Text(Location, "west"), Number(Serial, 5), .. extra], SnmpMib.Default), writeCommunity: "lab");

    private static SnmpAgent ActiveRow() => Agent(
        Number(Status, 1), Number(Storage, 2), Number(Retries, 3),
        new Varbind(Entry.Append(2).Concat(Lab), SnmpValue.ObjectIdentifier(Oid.Parse("1.3.6.1.6.1.1"))),
        new Varbind(Address, SnmpValue.OctetString([127, 0, 0, 1, 0, 162])),
        Text(Entry.Append(7).Concat(Lab), "lab"));

    private static SnmpMessage Set(params Varbind[] writes) => new()
    {
        Version = SnmpVersion.V2c,
        Community = "lab",
        Pdu = new Pdu { Type = PduType.SetRequest, RequestId = 12, Varbinds = writes },
    };

    private static async Task<Pdu> ReplyAsync(SnmpAgent agent, SnmpMessage message, SnmpRequestContext? context = null)
        => (await agent.HandleAsync(message, context ?? Writer, TestContext.Current.CancellationToken))!.Pdu;

    [Fact]
    public async Task A_serial_number_is_echoed_before_the_incrementAsync()
    {
        SnmpAgent agent = Agent();
        Pdu reply = await ReplyAsync(agent, Set(Number(Serial, 5)));
        Assert.Equal(SnmpErrorStatus.NoError, reply.Status);
        Assert.Equal(5, reply[0].Value.As<int>());
        Assert.Equal(6, agent.Values[Serial].As<int>());
        Assert.Equal(SnmpErrorStatus.InconsistentValue, (await ReplyAsync(agent, Set(Number(Serial, 5)))).Status);
    }

    [Fact]
    public async Task Two_managers_cannot_both_take_the_same_serial_numberAsync()
    {
        SnmpAgent agent = Agent();
        using var writers = new Barrier(2);
        CancellationToken stop = TestContext.Current.CancellationToken;
        // A legal interleaving. Both managers have validated the first binding by the time they
        // reach the second. The bound lets a serialized implementation proceed with one writer.
        SnmpRequestContext context = Writer with
        {
            WriteView = oid =>
            {
                if (oid == Name) writers.SignalAndWait(TimeSpan.FromSeconds(2), stop);
                return true;
            },
        };
        Task<Pdu> WriteAsync(string name, int id) => Task.Run(() =>
        {
            SnmpMessage message = Set(Number(Serial, 5), Text(Name, name));
            return ReplyAsync(agent, message with { Pdu = message.Pdu with { RequestId = id } }, context);
        }, stop);
        Pdu[] answers = await Task.WhenAll(WriteAsync("east", 1), WriteAsync("west", 2));
        Assert.Single(answers, p => p.Status == SnmpErrorStatus.NoError);
        Assert.Single(answers, p => p.Status == SnmpErrorStatus.InconsistentValue && p.ErrorIndex == 1);
    }

    [Fact]
    public async Task Reading_only_the_first_answer_still_applies_one_whole_twin_setAsync()
    {
        await using SnmpTwin twin = Agent().Twin;
        _ = await twin.SetAsync([Text(Name, "new"), Text(Location, "east")], TestContext.Current.CancellationToken)
            .FirstAsync(TestContext.Current.CancellationToken);
        Assert.Equal("new", twin.Values[Name].As<string>());
        Assert.Equal("east", twin.Values[Location].As<string>());
    }

    [Fact]
    public async Task A_failed_second_binding_leaves_the_first_unchangedAsync()
    {
        SnmpAgent agent = Agent();
        Pdu reply = await ReplyAsync(agent, Set(Text(Name, "new"), Number(Location, 9)));
        Assert.Equal((SnmpErrorStatus.WrongType, 2), (reply.Status, reply.ErrorIndex));
        Assert.Equal("old", agent.Values[Name].As<string>());
    }

    [Fact]
    public async Task SysName_is_at_most_255_octetsAsync()
    {
        SnmpAgent agent = Agent();
        Pdu reply = await ReplyAsync(agent, Set(Text(Location, "east"), Text(Name, new string('a', 256))));
        Assert.Equal((SnmpErrorStatus.WrongLength, 2), (reply.Status, reply.ErrorIndex));
        Assert.Equal("west", agent.Values[Location].As<string>());
    }

    [Fact]
    public async Task Target_retries_are_in_the_range_zero_to_255Async()
    {
        SnmpAgent agent = ActiveRow();
        Pdu reply = await ReplyAsync(agent, Set(Number(Retries, 256)));
        Assert.Equal(SnmpErrorStatus.WrongValue, reply.Status);
        Assert.Equal(3, agent.Values[Retries].As<int>());
    }

    [Fact]
    public async Task A_volatile_row_cannot_be_changed_to_permanentAsync()
    {
        SnmpAgent agent = ActiveRow();
        Pdu reply = await ReplyAsync(agent, Set(Number(Storage, 4)));
        Assert.Equal(SnmpErrorStatus.WrongValue, reply.Status);
        Assert.Equal(2, agent.Values[Storage].As<int>());
    }

    [Fact]
    public async Task An_incomplete_target_is_not_readyAsync()
    {
        SnmpAgent agent = Agent();
        Pdu reply = await ReplyAsync(agent, Set(Number(Status, 5)));
        Assert.Equal(SnmpErrorStatus.NoError, reply.Status);
        Assert.Equal(3, agent.Values[Status].As<int>());
    }

    [Fact]
    public async Task An_incomplete_target_cannot_go_activeAsync()
    {
        SnmpAgent agent = Agent();
        Pdu reply = await ReplyAsync(agent, Set(Number(Status, 4)));
        Assert.Equal(SnmpErrorStatus.InconsistentValue, reply.Status);
        Assert.False(agent.Values.ContainsKey(Status));
    }

    [Fact]
    public async Task An_active_target_address_cannot_change_in_placeAsync()
    {
        SnmpAgent agent = ActiveRow();
        Pdu reply = await ReplyAsync(agent, Set(new Varbind(Address, SnmpValue.OctetString([127, 0, 0, 1, 0, 163]))));
        Assert.Equal(SnmpErrorStatus.InconsistentValue, reply.Status);
    }

    [Fact]
    public async Task AgentX_test_does_not_publish_a_change_before_commitAsync()
    {
        SnmpAgent agent = Agent();
        var responder = new AgentXAgentResponder(agent);
        SnmpMessage message = Set(Text(Name, "new"));
        var request = new AgentXRequest(1, "", message, Writer, TimeSpan.FromSeconds(5));
        CancellationToken stop = TestContext.Current.CancellationToken;
        AgentXAnswer? answer = await responder.TestSetAsync(request, message.Pdu.Varbinds, stop);
        Assert.True(answer?.Succeeded);
        string during = agent.Values[Name].As<string>();
        await responder.CleanupSetAsync(request, stop);
        Assert.Equal("old", agent.Values[Name].As<string>());
        Assert.Equal("old", during);
    }

    [Fact]
    public async Task AgentX_abandoned_test_does_not_consume_a_serial_numberAsync()
    {
        SnmpAgent agent = Agent();
        var responder = new AgentXAgentResponder(agent);
        SnmpMessage message = Set(Number(Serial, 5));
        var request = new AgentXRequest(2, "", message, Writer, TimeSpan.FromSeconds(5));
        CancellationToken stop = TestContext.Current.CancellationToken;
        AgentXAnswer? answer = await responder.TestSetAsync(request, message.Pdu.Varbinds, stop);
        Assert.True(answer?.Succeeded);
        await responder.CleanupSetAsync(request, stop);
        Assert.Equal(5, agent.Values[Serial].As<int>());
    }

    [Fact]
    public async Task AgentX_undo_restores_the_serial_and_removes_a_created_rowAsync()
    {
        SnmpAgent agent = Agent();
        var responder = new AgentXAgentResponder(agent);
        SnmpMessage message = Set(Number(Serial, 5), Number(Status, 5));
        var request = new AgentXRequest(3, "", message, Writer, TimeSpan.FromSeconds(5));
        CancellationToken stop = TestContext.Current.CancellationToken;
        Assert.True((await responder.TestSetAsync(request, message.Pdu.Varbinds, stop))?.Succeeded);
        Assert.False(agent.Values.ContainsKey(Status));
        Assert.True((await responder.CommitSetAsync(request, stop)).Succeeded);
        Assert.Equal(6, agent.Values[Serial].As<int>());
        Assert.Equal(3, agent.Values[Status].As<int>());
        Assert.Equal(SnmpErrorStatus.NoError, (await ReplyAsync(agent, Set(Text(Location, "east")))).Status);
        Assert.True((await responder.UndoSetAsync(request, stop)).Succeeded);
        Assert.False(agent.Values.ContainsKey(Status));
        Assert.Equal(5, agent.Values[Serial].As<int>());
        Assert.Equal("east", agent.Values[Location].As<string>());
    }

    [Fact]
    public async Task AgentX_stale_commit_cannot_replace_a_later_writeAsync()
    {
        SnmpAgent agent = Agent();
        var responder = new AgentXAgentResponder(agent);
        SnmpMessage message = Set(Number(Serial, 5), Text(Name, "pending"));
        var request = new AgentXRequest(4, "", message, Writer, TimeSpan.FromSeconds(5));
        CancellationToken stop = TestContext.Current.CancellationToken;
        Assert.True((await responder.TestSetAsync(request, message.Pdu.Varbinds, stop))?.Succeeded);
        Assert.Equal(SnmpErrorStatus.NoError, (await ReplyAsync(agent, Set(Number(Serial, 5), Text(Name, "accepted")))).Status);
        Assert.Equal(SnmpErrorStatus.CommitFailed, (await responder.CommitSetAsync(request, stop)).Status);
        Assert.True((await responder.UndoSetAsync(request, stop)).Succeeded);
        Assert.Equal(6, agent.Values[Serial].As<int>());
        Assert.Equal("accepted", agent.Values[Name].As<string>());
    }

    [Theory]
    [InlineData("1.3.6.1.4.1.4294967295")]
    [InlineData("2.4294967215.1")]
    [InlineData("2.4294967216.1")]
    [InlineData("2.4294967295.1")]
    public void Oid_encoding_matches_the_framework(string dotted)
    {
        var reference = new AsnWriter(AsnEncodingRules.BER);
        reference.WriteObjectIdentifier(dotted);
        var writer = new BerWriter(stackalloc byte[32]);
        writer.WriteOid(Oid.Parse(dotted).Arcs);
        Assert.Equal(reference.Encode(), writer.Encoded.ToArray());
    }

    [Fact]
    public void A_large_second_arc_decodes_independently_of_the_writer()
    {
        const string Dotted = "2.4294967295.1";
        var reference = new AsnWriter(AsnEncodingRules.BER);
        reference.WriteObjectIdentifier(Dotted);
        var reader = new BerReader(reference.Encode());
        reader.ReadTlv(out ReadOnlySpan<byte> content);
        Span<uint> arcs = stackalloc uint[BerReader.MaxOidArcs];
        int count = BerReader.DecodeOid(content, arcs);
        Assert.Equal(Oid.Parse(Dotted).Arcs.ToArray(), arcs[..count].ToArray());
    }

    [Theory]
    [InlineData(2)]
    [InlineData(5)]
    public void A_definite_long_length_can_have_leading_zeroes(int width)
    {
        byte[] encoded = new byte[width + 3];
        encoded[0] = 4;
        encoded[1] = (byte)(0x80 | width);
        encoded[^2] = 1;
        encoded[^1] = 42;
        var reference = new AsnReader(encoded, AsnEncodingRules.BER);
        var reader = new BerReader(encoded);
        Assert.Equal(new byte[] { 42 }, reference.ReadOctetString());
        reader.ReadTlv(out ReadOnlySpan<byte> content);
        Assert.Equal(new byte[] { 42 }, content.ToArray());
    }

    [Fact]
    public void TryParse_reports_a_date_outside_the_CLR_range_without_throwing()
        => Assert.False(DateAndTime.TryParse([0x27, 0x10, 1, 1, 0, 0, 0, 0], out _));

    [Fact]
    public void TryParse_reports_a_UTC_instant_before_year_one_without_throwing()
        => Assert.False(DateAndTime.TryParse([0, 1, 1, 1, 0, 0, 0, 0, (byte)'+', 1, 0], out _));

    [Fact]
    public async Task A_bulk_answer_keeps_a_partial_last_row_in_request_orderAsync()
    {
        SnmpAgent agent = Agent();
        SnmpMessage message = Set() with
        {
            Pdu = new Pdu
            {
                Type = PduType.GetBulkRequest,
                MaxRepetitions = 3,
                Varbinds = [new Varbind(Name, SnmpValue.Null), new Varbind(Location, SnmpValue.Null)],
            },
        };
        int budget = Text(Location, "west").EncodedLength + 2 * Number(Serial, 5).EncodedLength;
        Pdu reply = await ReplyAsync(agent, message, Writer with { MaxResponseSize = budget });
        Assert.Equal(SnmpErrorStatus.NoError, reply.Status);
        Assert.Equal(new[] { Location, Serial, Serial }, reply.Select(v => v.Oid));
    }

    [Fact]
    public async Task A_binding_count_limit_does_not_turn_GETBULK_into_tooBigAsync()
    {
        var agent = new SnmpAgent(Agent().Twin) { MaxVarbindsPerRequest = 1 };
        SnmpMessage message = Set() with
        {
            Pdu = new Pdu
            {
                Type = PduType.GetBulkRequest,
                MaxRepetitions = 1,
                Varbinds = [new Varbind(Name, SnmpValue.Null), new Varbind(Location, SnmpValue.Null)],
            },
        };
        Pdu reply = await ReplyAsync(agent, message);
        Assert.NotEqual(SnmpErrorStatus.TooBig, reply.Status);
    }

    [Fact]
    public async Task Cancellation_stops_a_walk_of_multiple_roots_between_itemsAsync()
    {
        await using SnmpTwin twin = Agent().Twin;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        MibNode[] roots = [SnmpMib.Default["sysName"], SnmpMib.Default["sysLocation"]];
        await using IAsyncEnumerator<SnmpVariableSample> reading = twin.WalkAsync(roots, stop.Token).GetAsyncEnumerator(stop.Token);
        Assert.True(await reading.MoveNextAsync());
        Assert.Equal(Name, reading.Current.Object.Oid);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await reading.MoveNextAsync());
    }

    [Fact]
    public void A_comment_can_end_before_the_assignment_on_the_same_line()
    {
        const string Source = "TEST-MIB DEFINITIONS ::= BEGIN\nroot OBJECT IDENTIFIER -- note -- ::= { enterprises 32473 }\nEND";
        SmiRawDefinition item = Assert.Single(SmiParser.ParseModule("TEST-MIB", Source));
        Assert.Equal("enterprises", item.Anchor);
        Assert.Equal(32473u, Assert.Single(item.SubIds));
    }

    [Fact]
    public void A_fixed_index_and_a_final_implied_index_have_no_length_prefix()
    {
        SnmpValue?[] values = [SnmpValue.OctetString("abc"), SnmpValue.OctetString("ef")];
        Oid key = MibValues.JoinIndex(values, implied: true, fixedLengths: [3, 0]);
        Assert.Equal(Oid.Parse("97.98.99.101.102"), key);
        Assert.Equal(values, MibValues.SplitIndex(key, [SmiType.OctetString, SmiType.OctetString], implied: true, fixedLengths: [3, 0]));
    }

    private static X509Certificate2 Certificate(string subject)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        using X509Certificate2 made = request.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(1));
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pkcs12), null);
    }

    [Theory]
    [InlineData(5, 0)]
    [InlineData(32, 32)]
    public async Task A_TSM_reply_fits_the_advertised_message_sizeAsync(int engineLength, int nameLength)
    {
        using X509Certificate2 client = Certificate("CN=manager");
        using X509Certificate2 server = Certificate("CN=agent");
        var agent = new SnmpAgent(SnmpVariableSet.From(
            [Text(Name, new string('n', 190)), Text(Location, new string('z', 190))], SnmpMib.Default));
        await using var listener = new TlsSnmpListener(
            agent, new IPEndPoint(IPAddress.Loopback, 0), server,
            new SnmpTlsCertificateMap().Add(SnmpTlsCertificateMap.FingerprintOf(client), SnmpTlsMapping.Specified, "ops"));
        await using var exchange = new TlsSnmpExchange(_ => SnmpTls.Client(client, SnmpTls.Expect(SnmpTlsCertificateMap.FingerprintOf(server))));
        byte[] engine = new byte[engineLength];
        engine[0] = 0x80;
        engine[3] = 1;
        engine[4] = 5;
        var request = new V3Message
        {
            MessageId = 42,
            SecurityLevel = SnmpSecurityLevel.AuthPriv,
            MaxSize = 484,
            ScopedPdu = new ScopedPdu
            {
                ContextEngineId = engine,
                ContextName = new string('c', nameLength),
                Pdu = new Pdu
                {
                    Type = PduType.GetRequest,
                    RequestId = 42,
                    Varbinds = [new Varbind(Name, SnmpValue.Null), new Varbind(Location, SnmpValue.Null)],
                },
            },
        };
        ReadOnlyMemory<byte> reply = await exchange.ExchangeAsync(TsmCodec.Encode(request), request.MessageId,
            listener.EndPoint, TimeSpan.FromSeconds(8), TestContext.Current.CancellationToken);
        Pdu pdu = TsmCodec.Decode(reply).ScopedPdu!.Pdu;
        Assert.InRange(reply.Length, 1, request.MaxSize);
        Assert.Equal(nameLength == 0 ? SnmpErrorStatus.NoError : SnmpErrorStatus.TooBig, pdu.Status);
        Assert.Equal(nameLength == 0 ? 2 : 0, pdu.Varbinds.Count);
    }

    private sealed class Unanswered : ISnmpExchange
    {
        public List<int> MessageIds { get; } = [];

        public ValueTask<ReadOnlyMemory<byte>> ExchangeAsync(ReadOnlyMemory<byte> request, int requestId, IPEndPoint target,
            TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            MessageIds.Add(V3Codec.Decode(request, static _ => null, out _, out _).MessageId);
            throw new SnmpUnreachableException(SnmpUnreachableReason.NoAnswer, target);
        }

        public ValueTask SendAsync(ReadOnlyMemory<byte> datagram, IPEndPoint target, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task A_v3_retransmission_should_have_a_fresh_message_idAsync()
    {
        await using var wire = new Unanswered();
        await using var engine = new SnmpEngine(wire);
        var target = new SnmpTarget
        {
            Name = "lab",
            EndPoint = new IPEndPoint(IPAddress.Loopback, 161),
            Version = SnmpVersion.V3,
            User = UsmUsers.Define("lab", static user => user.WithEngineId("80001F88046F7073")),
            Retries = 1,
        };
        await using ISnmpChannel channel = engine.CreateChannel(target);
        CancellationToken stop = TestContext.Current.CancellationToken;
        await Assert.ThrowsAsync<SnmpUnreachableException>(async () => await channel.GetAsync([Name], stop).FirstAsync(stop));
        Assert.Equal(2, wire.MessageIds.Count);
        Assert.NotEqual(wire.MessageIds[0], wire.MessageIds[1]); // RFC 3412 section 6.2, SHOULD
    }

    private sealed class CustomAgent(bool stages) : ISnmpStagingAgent
    {
        public bool CanStage => stages;
        public int Published { get; private set; }
        public int Released { get; private set; }

        public ValueTask<SnmpMessage?> HandleAsync(SnmpMessage request, SnmpRequestContext context, CancellationToken cancellationToken = default)
        {
            if (!stages || context.PrepareSet is not { } stage)
                throw new InvalidOperationException("A non-staging adapter cannot be used for a test write.");
            stage(new Pending(this));
            return ValueTask.FromResult<SnmpMessage?>(request with { Pdu = request.Pdu with { Type = PduType.Response } });
        }

        private sealed class Pending(CustomAgent agent) : ISnmpSetTransaction
        {
            public ValueTask<bool> CommitAsync(CancellationToken cancellationToken = default)
            {
                agent.Published++;
                return ValueTask.FromResult(true);
            }

            public ValueTask<bool> UndoAsync(CancellationToken cancellationToken = default)
            {
                agent.Published = 0;
                return ValueTask.FromResult(true);
            }

            public ValueTask DisposeAsync()
            {
                agent.Released++;
                return ValueTask.CompletedTask;
            }
        }
    }

    [Fact]
    public async Task A_custom_agent_opts_in_and_its_transaction_is_released_onceAsync()
    {
        SnmpMessage message = Set(Text(Name, "new"));
        var request = new AgentXRequest(7, "", message, Writer, TimeSpan.FromSeconds(5));
        CancellationToken stop = TestContext.Current.CancellationToken;
        var unsupported = new AgentXAgentResponder(new CustomAgent(false));
        Assert.Equal(SnmpErrorStatus.NotWritable, (await unsupported.TestSetAsync(request, message.Pdu.Varbinds, stop))?.Status);
        var agent = new CustomAgent(true);
        var responder = new AgentXAgentResponder(new SnmpSecurityFloor(agent, SnmpSecurityLevel.NoAuthNoPriv));
        Assert.True((await responder.TestSetAsync(request, message.Pdu.Varbinds, stop))?.Succeeded);
        Assert.Equal(0, agent.Published);
        Assert.True((await responder.CommitSetAsync(request, stop)).Succeeded);
        await responder.CleanupSetAsync(request, stop);
        Assert.Equal(1, agent.Published);
        Assert.Equal(1, agent.Released);
        Assert.True((await responder.TestSetAsync(request, message.Pdu.Varbinds, stop))?.Succeeded);
        await responder.EndSessionAsync();
        Assert.Equal(1, agent.Published);
        Assert.Equal(2, agent.Released);
    }

    private static readonly byte[] ReceiverId = Convert.FromHexString("80001F8880AABBCCDD01020304");
    private static readonly UsmUser Sender = new() { UserName = "fixture" };

    private static UdpSnmpNotificationReceiver Receiver()
        => new(new IPEndPoint(IPAddress.Loopback, 0), usm: new UsmEngine(ReceiverId, [Sender], engineBoots: 3));

    private static async Task<(int Length, Pdu Response)> InformAsync(UdpSnmpNotificationReceiver receiver,
        UdpSnmpExchange exchange, int id, int limit, Oid notification, CancellationToken token)
    {
        var request = new V3Message
        {
            MessageId = id,
            MaxSize = limit,
            Security = new UsmSecurityParameters { EngineId = ReceiverId, EngineBoots = 3, UserName = Sender.UserName },
            ScopedPdu = new ScopedPdu
            {
                ContextEngineId = Convert.FromHexString("80001F8880597CD91E858F036B"),
                Pdu = new Pdu
                {
                    Type = PduType.InformRequest,
                    RequestId = id,
                    Varbinds =
                    [
                        new Varbind(Oid.Parse("1.3.6.1.2.1.1.3.0"), SnmpValue.TimeTicks(60)),
                        new Varbind(Oid.Parse("1.3.6.1.6.3.1.1.4.1.0"), SnmpValue.ObjectIdentifier(notification)),
                        Text(Name, new string('n', 200)), Text(Location, new string('z', 200)),
                    ],
                },
            },
        };
        byte[] bytes = V3Codec.Encode(request, new UsmCredentials { UserName = Sender.UserName }, default);
        ReadOnlyMemory<byte> answer = await exchange.ExchangeAsync(bytes, id, receiver.EndPoint, TimeSpan.FromSeconds(5), token);
        Pdu response = V3Codec.Decode(answer, static _ => null, out _, out _).ScopedPdu!.Pdu;
        Assert.Equal(PduType.Response, response.Type);
        Assert.Equal(id, response.RequestId);
        return (answer.Length, response);
    }

    [Theory]
    [InlineData(484)]
    [InlineData(1472)]
    public async Task An_inform_acknowledgement_respects_the_originators_limitAsync(int limit)
    {
        await using var receiver = Receiver();
        await using var exchange = new UdpSnmpExchange();
        (int length, Pdu reply) = await InformAsync(receiver, exchange, 42, limit,
            Oid.Parse("1.3.6.1.6.3.1.1.5.1"), TestContext.Current.CancellationToken);
        Assert.InRange(length, 1, limit);
        Assert.Equal(limit == 484 ? SnmpErrorStatus.TooBig : SnmpErrorStatus.NoError, reply.Status);
        Assert.Equal(limit == 484 ? 0 : 4, reply.Varbinds.Count);
    }

    [Fact]
    public async Task An_inform_too_large_to_acknowledge_is_not_deliveredAsync()
    {
        await using var receiver = Receiver();
        await using var exchange = new UdpSnmpExchange();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        stop.CancelAfter(TimeSpan.FromSeconds(12));
        Oid cold = Oid.Parse("1.3.6.1.6.3.1.1.5.1");
        Oid warm = Oid.Parse("1.3.6.1.6.3.1.1.5.2");
        _ = await InformAsync(receiver, exchange, 42, 484, cold, stop.Token);
        _ = await InformAsync(receiver, exchange, 43, 1472, warm, stop.Token);
        Assert.Equal(warm, (await receiver.FirstAsync(stop.Token)).TrapOid);
    }
}
