// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;

namespace Snippets.HowTo;

// docfx/articles/how-to/serve-an-agent.md: a set, a twin, decorators, the configuration, the listener, the plane, v3, TCP.
internal static class ServeAnAgent
{
    public static async Task<SnmpVariableSet> ServeASetAsync(SnmpMib mib)
    {
        #region serve-an-agent-serve-a-set
        SnmpVariableSet values = SnmpVariableSet.From(
        [
            new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("app-1")),
            new Varbind(Oid.Parse("1.3.6.1.2.1.1.1.0"), SnmpValue.OctetString("exposing app state over SNMP")),
        ], mib);

        await using ISnmpListener agent = values.Serve(new IPEndPoint(IPAddress.Any, 161), community: "public");
        Console.WriteLine($"listening on {agent.EndPoint}");
        #endregion
        return values;
    }

    public static async Task WriteCommunityAsync(SnmpVariableSet values)
    {
        #region serve-an-agent-write-community
        await using ISnmpListener lab = values.Serve(new IPEndPoint(IPAddress.Loopback, 0), community: "public", writeCommunity: "public");
        #endregion
    }

    public static async Task TwinAsync(SnmpMib mib)
    {
        #region serve-an-agent-twin
        await using var twin = new SnmpTwin(new SnmpTarget { Name = "app-1", EndPoint = IPEndPoint.Parse("127.0.0.1:161") }, mib);
        await using ISnmpListener live = twin.Serve(community: "public");

        await twin.WriteAsync(new SnmpVariableSample(mib.Reference("sysName.0"), SnmpValue.OctetString("app-1"), DateTimeOffset.UtcNow));
        #endregion
    }

    public static async Task DecorateAsync(SnmpVariableSet values)
    {
        #region serve-an-agent-decorate
        ISnmpAgent guarded = new SnmpAgent(values, community: "public")
            .WithVacm(new Vacm()
                .AddCommunity("public", "readers")
                .AddView("systemOnly", "1.3.6.1.2.1.1")
                .Grant("readers", readView: "systemOnly"));

        await using ISnmpListener listener = guarded.Serve(new IPEndPoint(IPAddress.Loopback, 0));
        #endregion
    }

    [ConfigurationExample("serve-an-agent-agents")]
    public static FathomConfiguration Agents()
    {
        #region serve-an-agent-agents
        FathomConfiguration configuration = new FathomConfiguration()
            .Agent("sim", sim => sim
                .WithBind("0.0.0.0:1161")
                .WithServes("captures/core-1.json")                     // File.WriteAllText("captures/core-1.json", set.ToJson())
                .WithCommunity("public")
                .WithWriteCommunity("private")                          // rwcommunity; WithWriteUsers("ops") is rwuser
                .WithConcurrency(4)
                .WithNetworkCommunity("10.0.0.0/8", "ops")              // optional: a community per source network
                .WithNetworkWriteCommunity("10.0.0.0/8", "ops-rw"));    // optional: a listed network writes only with its own entry
        #endregion
        return configuration;
    }

    public static async Task FromConfigurationAsync(IConfiguration settings, SnmpVariableSet values)
    {
        #region serve-an-agent-configuration
        FathomContext context = FathomContext.From(settings.GetSection("Fathom"),     // the agent's section, without Serves
            services => services.AddSnmpAgent("sim", _ => new SnmpAgent(values, community: "public")));

        await using ISnmpListener sim = context.Agents.Create("sim");
        #endregion
    }

    public static async Task TuneTheListenerAsync(SnmpVariableSet values)
    {
        #region serve-an-agent-listener-options
        await using var listener = new UdpSnmpListener(
            new SnmpAgent(values, community: "public"),
            new IPEndPoint(IPAddress.Any, 161),
            options: new SnmpListenerOptions { Concurrency = 8, Queue = 4096, ReceiveBuffer = 4 * 1024 * 1024 });
        #endregion
    }

    public static async Task<IPEndPoint> TwinsAsync(FathomContext context)
    {
        #region serve-an-agent-twins
        await using SnmpServedTwins proxies = context.Plane!.Serve();
        IPEndPoint core1 = proxies.EndPoints["core-1"];
        #endregion
        return core1;
    }

    public static async Task ServeV3Async(SnmpVariableSet values)
    {
        #region serve-an-agent-v3
        UsmUser user = UsmUsers.Define("ops", u => u.WithAuth(AuthProtocol.HmacSha256, "auth-pass-1234").WithPriv(PrivProtocol.Aes128, "priv-pass-1234"));
        SnmpEngineIdentity identity = SnmpEngineIdentity.FromFile("/var/lib/fathom/engine.state", enterpriseNumber: 32473);

        await using var listener = new UdpSnmpListener(
            new SnmpAgent(values, writeUsers: ["ops"]),
            new IPEndPoint(IPAddress.Any, 161),
            usm: new UsmEngine(identity.EngineId.ToArray(), [user], engineBoots: identity.Boots));
        #endregion
    }

    public static async Task ServeTcpAsync(SnmpVariableSet values)
    {
        #region serve-an-agent-tcp
        await using var listener = new TcpSnmpListener(new SnmpAgent(values), new IPEndPoint(IPAddress.Any, 161));
        #endregion
    }

    public static async Task<SnmpVariableSet> ReadTcpAsync()
    {
        #region serve-an-agent-tcp-read
        await using var exchange = new TcpSnmpExchange();
        await using var channel = new SnmpChannel(
            new SnmpTarget { Name = "core-1", EndPoint = IPEndPoint.Parse("192.0.2.10:161"), Retries = 0 },
            exchange,
            new BerSnmpCodec());
        SnmpVariableSet system = await channel.GetVariablesAsync(["sysDescr.0"]);
        #endregion
        return system;
    }
}
