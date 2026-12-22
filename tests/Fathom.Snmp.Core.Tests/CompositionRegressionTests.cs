// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom.Mibs;
using Fathom.Snmp;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>What is composed is what was asked for, and what is started is stopped.</b> Each case pins something that
/// once compiled, resolved, and then did nothing or never ended: a v3 sender built without its v3 pieces, a
/// Security section whose users no store ever served, and a typed observation whose polls outlived it.
/// </summary>
public sealed class CompositionRegressionTests
{
    [Fact]
    public async Task The_registered_notification_sender_mints_a_v3_sender_for_a_v3_target()
    {
        var services = new ServiceCollection();
        services.AddSnmpNotificationSender();
        await using ServiceProvider provider = services.BuildServiceProvider();

        ISnmpNotificationSenderFactory senders = provider.GetRequiredService<ISnmpNotificationSenderFactory>();
        ISnmpNotificationSender sender = senders.Create(new SnmpTarget
        {
            Name = "nms-1",
            EndPoint = new IPEndPoint(IPAddress.Loopback, 162),
            Version = SnmpVersion.V3,
            User = UsmUsers.Define("ops", u => u.WithAuth(AuthProtocol.HmacSha256, "auth-pass-1234")),
        });

        await using V3SnmpNotificationSender v3 = Assert.IsType<V3SnmpNotificationSender>(sender);
    }

    /// <summary>
    /// <b>A v3 inform is retransmitted as its target says.</b> The v3 sender's channel leaves RFC 3413's retransmit loop
    /// to the resilience at the exchange beneath it, and the factory handed it the bare transport, so a v3 inform went
    /// out once whatever <see cref="SnmpTarget.Retries"/> said. Against a manager that never answers, two retries are
    /// three datagrams -- here the engine discovery an inform begins with, sent again until it gives up.
    /// </summary>
    [Fact]
    public async Task A_v3_inform_is_sent_again_as_often_as_its_target_says()
    {
        using var silent = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.InterNetwork, System.Net.Sockets.SocketType.Dgram, System.Net.Sockets.ProtocolType.Udp);
        silent.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        var services = new ServiceCollection();
        services.AddSnmpNotificationSender();
        await using ServiceProvider provider = services.BuildServiceProvider();
        ISnmpNotificationSender sender = provider.GetRequiredService<ISnmpNotificationSenderFactory>().Create(new SnmpTarget
        {
            Name = "nms-1",
            EndPoint = (IPEndPoint)silent.LocalEndPoint!,
            Version = SnmpVersion.V3,
            User = UsmUsers.Define("ops", u => u.WithAuth(AuthProtocol.HmacSha256, "auth-pass-1234")),
            Timeout = TimeSpan.FromMilliseconds(200),
            Retries = 2,
        });

        bool acknowledged;
        try { acknowledged = await SnmpNotifications.Inform(Oid.Parse("1.3.6.1.6.3.1.1.5.3")).SendAsync(sender, TestContext.Current.CancellationToken); }
        catch (SnmpException) { acknowledged = false; }

        int datagrams = 0;
        byte[] buffer = new byte[2048];
        while (silent.Available > 0) { silent.Receive(buffer); datagrams++; }
        Assert.False(acknowledged);
        Assert.Equal(3, datagrams);
        await ((IAsyncDisposable)sender).DisposeAsync();
    }

    [Fact]
    public async Task The_users_the_configuration_declares_are_the_default_user_store()
    {
        var services = new ServiceCollection();
        services.AddFathom(snmp => snmp.AddUser("ops", AuthProtocol.HmacSha256, "ops-auth-passphrase", PrivProtocol.Aes128, "ops-priv-passphrase"));
        await using ServiceProvider provider = services.BuildServiceProvider();

        IUsmUserStore store = provider.GetRequiredService<IUsmUserStore>();

        Assert.True(store.GetUsers().ContainsKey("ops"));
    }

    [Fact]
    public async Task A_user_store_the_host_registers_wins_over_the_configuration()
    {
        var mine = new InMemoryUsmUserStore([UsmUsers.Define("vault", u => u.WithAuth(AuthProtocol.HmacSha256, "auth-pass-1234"))]);
        var services = new ServiceCollection();
        services.AddSingleton<IUsmUserStore>(mine);
        services.AddFathom(snmp => snmp.AddUser("ops", AuthProtocol.HmacSha256, "ops-auth-passphrase", PrivProtocol.Aes128, "ops-priv-passphrase"));
        await using ServiceProvider provider = services.BuildServiceProvider();

        Assert.Same(mine, provider.GetRequiredService<IUsmUserStore>());
    }

    [Fact]
    public async Task A_typed_watch_stops_the_polls_it_started_when_the_reader_stops()
    {
        var polls = new Disposal();
        var source = new OnePollable(FathomMonitor.Over(AsyncEnumerable.Empty<SnmpVariableSample>(), polls));

        await foreach (SnmpRowSample<IfMib.IfEntry> _ in source.Watch(IfMib.IfTable, TimeSpan.FromSeconds(10)))
        {
        }

        Assert.True(polls.Disposed);
    }

    private sealed class Disposal : IAsyncDisposable
    {
        public bool Disposed { get; private set; }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class OnePollable(FathomMonitor monitor) : IFathomPollable, ISnmpQueryable
    {
        public IAsyncEnumerable<SnmpVariableSample> GetAsync(IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken = default)
            => AsyncEnumerable.Empty<SnmpVariableSample>();

        public IAsyncEnumerable<SnmpVariableSample> WalkAsync(SnmpObjectReference root, CancellationToken cancellationToken = default)
            => AsyncEnumerable.Empty<SnmpVariableSample>();

        public FathomMonitor Watch(FathomPollPlan plan) => monitor;
    }
}
