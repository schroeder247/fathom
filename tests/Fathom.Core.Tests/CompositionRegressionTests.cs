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

    [Fact]
    public async Task The_users_the_configuration_declares_are_the_default_user_store()
    {
        var services = new ServiceCollection();
        services.AddSnmp(snmp => snmp.AddUser("ops", AuthProtocol.HmacSha256, "ops-auth-passphrase", PrivProtocol.Aes128, "ops-priv-passphrase"));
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
        services.AddSnmp(snmp => snmp.AddUser("ops", AuthProtocol.HmacSha256, "ops-auth-passphrase", PrivProtocol.Aes128, "ops-priv-passphrase"));
        await using ServiceProvider provider = services.BuildServiceProvider();

        Assert.Same(mine, provider.GetRequiredService<IUsmUserStore>());
    }

    [Fact]
    public async Task A_typed_observation_stops_the_polls_it_started_when_the_reader_stops()
    {
        var polls = new Disposal();
        var source = new OnePollable(SnmpMonitor.Over(AsyncEnumerable.Empty<SnmpVariableSample>(), polls));

        await foreach (SnmpRowSample<IfMib.IfEntry> _ in source.Observe(IfMib.IfTable, TimeSpan.FromSeconds(10)))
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

    private sealed class OnePollable(SnmpMonitor monitor) : ISnmpPollable
    {
        public SnmpMonitor Observe(SnmpPollPlan plan) => monitor;
    }
}
