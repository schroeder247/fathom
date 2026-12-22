// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Security.Cryptography;
using Fathom.Snmp;
using Xunit;
using Oid = Fathom.Snmp.Oid;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>USM key change</b> (RFC 3414 §5): the <c>KeyChange</c> convention, the <c>usmUserTable</c> instance it is written
/// to, a manager changing keys through <see cref="V3SnmpChannel.ChangeKeysAsync"/>, and an engine taking the change.
/// </summary>
public sealed class UsmKeyChangeTests
{
    private static readonly Oid SysDescr = Oid.Parse("1.3.6.1.2.1.1.1.0");
    private static readonly byte[] EngineId = [0x80, 0x00, 0x1f, 0x88, 0x80, 0x0a, 0x0b, 0x0c, 0x0d];

    /// <summary>With MD5 and a 16-octet key the delta is one hash: MD5(old || random) XOR new, after the random component.</summary>
    [Fact]
    public void A_one_block_key_change_is_the_rfc_construction()
    {
        byte[] oldKey = RandomNumberGenerator.GetBytes(16), newKey = RandomNumberGenerator.GetBytes(16), random = RandomNumberGenerator.GetBytes(16);

        byte[] value = UsmKeyChange.Encode(AuthProtocol.HmacMd5, oldKey, newKey, random);

#pragma warning disable CA5351 // MD5 is the protocol's hash here, recomputed to check the construction
        byte[] mask = MD5.HashData([.. oldKey, .. random]);
#pragma warning restore CA5351
        Assert.Equal(random, value[..16]);
        Assert.Equal(newKey.Select((octet, i) => (byte)(octet ^ mask[i])), value[16..]);
    }

    /// <summary>Whatever the hash and the key's length, a key change decodes under the old key to the new one.</summary>
    [Theory]
    [InlineData(AuthProtocol.HmacMd5, 16)]
    [InlineData(AuthProtocol.HmacSha1, 20)]
    [InlineData(AuthProtocol.HmacSha1, 32)]      // an AES-256 key under SHA-1: two hash blocks, the second cut short
    [InlineData(AuthProtocol.HmacSha224, 28)]
    [InlineData(AuthProtocol.HmacSha256, 32)]
    [InlineData(AuthProtocol.HmacSha512, 64)]
    public void A_key_change_decodes_to_the_new_key(AuthProtocol hash, int length)
    {
        byte[] oldKey = RandomNumberGenerator.GetBytes(length), newKey = RandomNumberGenerator.GetBytes(length);

        byte[] value = UsmKeyChange.Encode(hash, oldKey, newKey);

        Assert.Equal(2 * length, value.Length);
        Assert.Equal(newKey, UsmKeyChange.Decode(hash, oldKey, value));
        Assert.NotEqual(newKey, UsmKeyChange.Decode(hash, RandomNumberGenerator.GetBytes(length), value));
        Assert.Null(UsmKeyChange.Decode(hash, oldKey, value.AsSpan(1)));
    }

    /// <summary>The instance is the column, then the engine ID and the user name, each with its length first.</summary>
    [Fact]
    public void The_instance_carries_the_engine_and_the_user_as_length_prefixed_indexes()
    {
        Oid instance = UsmKeyChange.Instance(UsmKeyChange.Column(privacy: true, own: true), [0x80, 0, 0, 0, 1], "ops");

        Assert.Equal(Oid.Parse("1.3.6.1.6.3.15.1.2.2.1.10.5.128.0.0.0.1.3.111.112.115"), instance);
        Assert.True(UsmKeyChange.TryParseInstance(instance, out uint column, out byte[] engine, out string name));
        Assert.Equal(10u, column);
        Assert.Equal(new byte[] { 0x80, 0, 0, 0, 1 }, engine);
        Assert.Equal("ops", name);
        Assert.False(UsmKeyChange.TryParseInstance(Oid.Parse("1.3.6.1.6.3.15.1.2.2.1.10.5.128.0"), out _, out _, out _));
    }

    private static UsmUser User(string name, string auth, string priv) => UsmUsers.Define(name, u => u
        .WithAuth(AuthProtocol.HmacSha256, auth)
        .WithPriv(PrivProtocol.Aes128, priv));

    /// <summary>An exchange that hands each request to a USM engine in front of an agent, as a listener does.</summary>
    private sealed class Engine(UsmEngine usm, ISnmpAgent agent) : ISnmpExchange
    {
        public async ValueTask<ReadOnlyMemory<byte>> ExchangeAsync(ReadOnlyMemory<byte> request, int requestId, IPEndPoint target, TimeSpan timeout, CancellationToken cancellationToken = default)
            => await usm.ProcessAsync(request, agent, cancellationToken) is { } answer
                ? answer
                : throw new SnmpUnreachableException(SnmpUnreachableReason.NoAnswer, target, "the engine sent nothing");

        public ValueTask SendAsync(ReadOnlyMemory<byte> datagram, IPEndPoint target, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static Engine Agent(params UsmUser[] users) => Agent(users, [.. users.Select(user => user.UserName)]);

    // The users the engine knows, and those of them the agent lets write: a key change is a SET like any other.
    private static Engine Agent(UsmUser[] users, string[] writers) => new(
        new UsmEngine(EngineId, users),
        new SnmpAgent(SnmpVariableSet.From([new Varbind(SysDescr, SnmpValue.OctetString("a switch"u8.ToArray()))], SnmpMib.Default), writeUsers: writers));

    private static V3SnmpChannel Channel(Engine engine, UsmUser user) => new(
        engine, RandomRequestIds.Shared, new CounterSaltSource(), new UsmEngineCache(),
        new SnmpTarget { Name = "core-1", EndPoint = new IPEndPoint(IPAddress.Loopback, 161), User = user, Retries = 0 });

    /// <summary>A user changes its own keys in one SET; the new keys read and the old ones no longer do.</summary>
    [Fact]
    public async Task A_user_changes_its_own_keys()
    {
        UsmUser before = User("ops", "auth-pass-1234", "priv-pass-1234");
        UsmUser after = User("ops", "auth-pass-5678", "priv-pass-5678");
        Engine agent = Agent(before);
        await using V3SnmpChannel channel = Channel(agent, before);

        await channel.ChangeKeysAsync(after, cancellationToken: TestContext.Current.CancellationToken);

        await using V3SnmpChannel renewed = Channel(agent, after);
        Assert.Equal("a switch", (await renewed.GetVariablesAsync([SysDescr.ToString()], cancellationToken: TestContext.Current.CancellationToken)).Get<string>(SysDescr.ToString()));
        await using V3SnmpChannel stale = Channel(agent, before);
        await Assert.ThrowsAnyAsync<SnmpException>(async () => await stale.GetVariablesAsync([SysDescr.ToString()], cancellationToken: TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// A key change is asked of the responder like any SET (RFC 3415 §3.2): a user no layer granted writes is refused
    /// <c>authorizationError</c> and its keys stand. The engine used to apply the change before anything was asked,
    /// so any holder of a shared read-only user could lock the others out.
    /// </summary>
    [Fact]
    public async Task A_user_no_layer_lets_write_cannot_change_even_its_own_keys()
    {
        UsmUser reader = User("audit", "auth-pass-aaaa", "priv-pass-aaaa");
        Engine agent = Agent([reader], writers: []);
        await using V3SnmpChannel channel = Channel(agent, reader);

        SnmpErrorException refused = await Assert.ThrowsAsync<SnmpErrorException>(
            () => channel.ChangeKeysAsync(User("audit", "auth-pass-bbbb", "priv-pass-bbbb"), cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal(SnmpErrorStatus.AuthorizationError, refused.ErrorStatus);
        await using V3SnmpChannel still = Channel(agent, reader);
        Assert.Equal("a switch", (await still.GetVariablesAsync([SysDescr.ToString()], cancellationToken: TestContext.Current.CancellationToken)).Get<string>(SysDescr.ToString()));
    }

    /// <summary>A write view that leaves the key columns out refuses the change <c>noAccess</c>; one that holds them allows it.</summary>
    [Fact]
    public async Task A_write_view_decides_whether_the_key_columns_may_be_written()
    {
        UsmUser ops = User("ops", "auth-pass-1234", "priv-pass-1234");
        var served = new SnmpAgent(SnmpVariableSet.From([new Varbind(SysDescr, SnmpValue.OctetString("a switch"u8.ToArray()))], SnmpMib.Default));
        bool admits = false;
        var engine = new Engine(new UsmEngine(EngineId, [ops]), new Viewed(served, _ => admits));
        await using V3SnmpChannel channel = Channel(engine, ops);

        SnmpErrorException refused = await Assert.ThrowsAsync<SnmpErrorException>(
            () => channel.ChangeKeysAsync(User("ops", "auth-pass-5678", "priv-pass-5678"), cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(SnmpErrorStatus.NoAccess, refused.ErrorStatus);

        admits = true;
        await channel.ChangeKeysAsync(User("ops", "auth-pass-5678", "priv-pass-5678"), cancellationToken: TestContext.Current.CancellationToken);
    }

    // What an access-control layer above the agent does: it resolves the requester's write view and passes the request on.
    private sealed class Viewed(ISnmpAgent inner, Func<Oid, bool> writeView) : ISnmpAgent
    {
        public ValueTask<SnmpMessage?> HandleAsync(SnmpMessage request, SnmpRequestContext context, CancellationToken cancellationToken = default)
            => inner.HandleAsync(request, context with { WriteView = writeView }, cancellationToken);
    }

    /// <summary>Another user's row is not this user's to change: <c>noAccess</c>, and that user's keys stand.</summary>
    [Fact]
    public async Task Another_user_s_keys_are_refused()
    {
        UsmUser ops = User("ops", "auth-pass-1234", "priv-pass-1234");
        UsmUser audit = User("audit", "auth-pass-aaaa", "priv-pass-aaaa");
        Engine agent = Agent(ops, audit);
        await using V3SnmpChannel channel = Channel(agent, ops);

        SnmpErrorException refused = await Assert.ThrowsAsync<SnmpErrorException>(
            () => channel.ChangeKeysAsync(User("audit", "auth-pass-bbbb", "priv-pass-bbbb"), audit, TestContext.Current.CancellationToken));

        Assert.Equal(SnmpErrorStatus.NoAccess, refused.ErrorStatus);
        await using V3SnmpChannel still = Channel(agent, audit);
        Assert.Equal("a switch", (await still.GetVariablesAsync([SysDescr.ToString()], cancellationToken: TestContext.Current.CancellationToken)).Get<string>(SysDescr.ToString()));
    }

    /// <summary>A value that is not twice the key's length is <c>wrongLength</c>, and a row at another engine <c>noCreation</c>.</summary>
    [Fact]
    public async Task A_malformed_or_misplaced_key_change_is_refused()
    {
        UsmUser ops = User("ops", "auth-pass-1234", "priv-pass-1234");
        Engine agent = Agent(ops);
        await using V3SnmpChannel channel = Channel(agent, ops);
        Oid own = UsmKeyChange.Instance(UsmKeyChange.Column(privacy: false, own: true), EngineId, "ops");
        Oid elsewhere = UsmKeyChange.Instance(UsmKeyChange.Column(privacy: false, own: true), [0x80, 0, 0, 0, 9], "ops");

        SnmpErrorException tooShort = await Assert.ThrowsAsync<SnmpErrorException>(async () =>
            await channel.SetAsync([new Varbind(own, SnmpValue.OctetString(new byte[10]))], TestContext.Current.CancellationToken).ToListAsync(TestContext.Current.CancellationToken));
        SnmpErrorException misplaced = await Assert.ThrowsAsync<SnmpErrorException>(async () =>
            await channel.SetAsync([new Varbind(elsewhere, SnmpValue.OctetString(new byte[64]))], TestContext.Current.CancellationToken).ToListAsync(TestContext.Current.CancellationToken));

        Assert.Equal(SnmpErrorStatus.WrongLength, tooShort.ErrorStatus);
        Assert.Equal(SnmpErrorStatus.NoCreation, misplaced.ErrorStatus);
    }

    /// <summary>A KeyChange changes keys, never a protocol: a replacement on another protocol is refused before anything is sent.</summary>
    [Fact]
    public async Task A_replacement_on_another_protocol_is_refused()
    {
        UsmUser ops = User("ops", "auth-pass-1234", "priv-pass-1234");
        await using V3SnmpChannel channel = Channel(Agent(ops), ops);

        await Assert.ThrowsAsync<ArgumentException>(() => channel.ChangeKeysAsync(
            UsmUsers.Define("ops", u => u.WithAuth(AuthProtocol.HmacSha1, "auth-pass-5678")), cancellationToken: TestContext.Current.CancellationToken));
    }
}
