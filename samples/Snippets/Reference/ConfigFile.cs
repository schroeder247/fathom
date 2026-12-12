// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Threading.Channels;
using Fathom;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Snippets.Reference;

// docfx/articles/reference/config-file.md: the configuration's every key; one graph, two faces.
internal static class ConfigFile
{
    public static async Task TwoFacesAsync(string[] args, IConfiguration configuration)
    {
        #region config-file-two-faces
        // The host's own configuration is the configuration, under its Fathom section, followed as the host reloads it.
        HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);
        builder.Services.AddFathom();

        // Or a configuration given explicitly (its Fathom section is read); or one in code; or a hashtable from a shell.
        await using FathomContext context = FathomContext.From(configuration);
        #endregion
    }

    [ConfigurationExample("config-file-top-level")]
    public static FathomConfiguration TopLevel()
    {
        #region config-file-top-level
        FathomConfiguration configuration = new FathomConfiguration()
            .Environment("lab", lab => lab
                .WithInterval(TimeSpan.FromSeconds(30))
                .WithTimeout(TimeSpan.FromSeconds(2))
                .WithRetries(1)
                .Scope("dc-a", dc => dc.Target("core-1", "10.0.0.1")))
            .Watch("system", system => system.WithObjects("sysUpTime", "sysName"));
        #endregion
        return configuration;
    }

    [ConfigurationExample("config-file-exchange")]
    public static FathomConfiguration Exchange()
    {
        #region config-file-exchange
        FathomConfiguration configuration = new FathomConfiguration()
            .WithExchange(exchange =>
            {
                exchange.Sockets = 4;
                exchange.InFlight = 16384;
                exchange.Queue = 4096;
                exchange.ReceiveBuffer = 8388608;
            });
        #endregion
        return configuration;
    }

    [ConfigurationExample("config-file-logging")]
    public static FathomConfiguration Logging()
    {
        #region config-file-logging
        FathomConfiguration configuration = new FathomConfiguration()
            .WithLogging(logging => logging
                .WithLevel(LogLevel.Information)
                .WithKind(FathomLogKind.Wire, LogLevel.Debug)
                .WithProvider("Console", LogLevel.Warning)
                .WithBuffer(LogLevel.Debug));
        #endregion
        return configuration;
    }

    [ConfigurationExample("config-file-security")]
    public static FathomConfiguration Security()
    {
        #region config-file-security
        FathomConfiguration configuration = new FathomConfiguration()
            .AddUser("ops", AuthProtocol.HmacSha1, "ops-auth-passphrase", PrivProtocol.Aes128, "ops-priv-passphrase");
        #endregion
        return configuration;
    }

    [ConfigurationExample("config-file-identify")]
    public static FathomConfiguration Identify()
    {
        #region config-file-identify
        FathomConfiguration configuration = new FathomConfiguration()
            .WithIdentify(every: TimeSpan.FromHours(1), hops: 2);
        #endregion
        return configuration;
    }

    [ConfigurationExample("config-file-mibs")]
    public static FathomConfiguration Mibs()
    {
        #region config-file-mibs
        FathomConfiguration configuration = new FathomConfiguration()
            .WithMibs(mibs =>
            {
                mibs.Directories.Add("/usr/share/snmp/mibs");
                mibs.Directories.Add("vendors/**/*-MIB");
                mibs.Modules.Add("mibs/ACME-MIB.mib");
                mibs.Assemblies.Add("~/.local/share/fathom-snmp/mibs/3f2a9c01d4e5b6a7/Fathom.Mibs.ACME-MIB.dll");
                mibs.Settle = TimeSpan.FromSeconds(5);
            });
        #endregion
        return configuration;
    }

    [ConfigurationExample("config-file-policies")]
    public static FathomConfiguration Policies()
    {
        #region config-file-policies
        FathomConfiguration configuration = new FathomConfiguration()
            .AddUser("ops", AuthProtocol.HmacSha1, "ops-auth-passphrase", PrivProtocol.Aes128, "ops-priv-passphrase")
            .Policy("v3-for-core", policy => policy
                .Where("Tag(\"role\") == \"core\"")
                .Modify(set => set.WithUser("ops")))                  // a user Security declares
            .Policy("cisco-detail", policy => policy
                .Where("Tag(\"vendor\") == \"cisco\"")
                .Append(add => add.WithWatches("cisco-cpu").WithTags("detail=full")))
            .Policy("no-v1", policy => policy
                .Where("Version == \"V1\"")
                .Deny())
            .Policy("seen", policy => policy
                .Where("In(\"10.99.0.0/16\")")
                .Audit("a device in the quarantine range", LogLevel.Warning))
            .Policy("port-down", policy => policy                 // reacts to what the device reports
                .Observing("Object.Name == \"ifOperStatus.1\" && Value.ToInt64() == 2")
                .WithHolds(TimeSpan.FromMinutes(5))
                .Modify(set => set.WithInterval(TimeSpan.FromSeconds(10))))
            .Environment("acme", acme => acme
                .Assign("no-v1")                                      // in force beneath the environment
                .Scope("hq", hq => hq
                    .Assign("v3-for-core")                            // and beneath hq
                    .Target("lab-1", "10.40.9.1", lab => lab.Exempt("no-v1"))));
        #endregion
        return configuration;
    }

    [ConfigurationExample("config-file-environments")]
    public static FathomConfiguration Environments()
    {
        #region config-file-environments
        FathomConfiguration configuration = new FathomConfiguration()
            .Environment("acme", acme => acme
                .WithExchange(exchange => exchange.Bind = "10.200.1.5")   // this address space is reached from this interface
                .WithUser("ops")                                           // v3 as ops, unless a scope says otherwise
                .WithTimeout(TimeSpan.FromSeconds(2))
                .Scope("hq", hq => hq
                    .WithCommunity("hq-ro")
                    .Target("core-1", "10.40.1.1", core => core.WithTags("role=core"))))
            .Environment("globex", globex => globex
                .Scope("dc", dc => dc.Target("core-1", "10.40.1.1")));     // the same address, a different device
        #endregion
        return configuration;
    }

    [ConfigurationExample("config-file-scopes")]
    public static FathomConfiguration Scopes()
    {
        #region config-file-scopes
        FathomConfiguration configuration = new FathomConfiguration()
            .Environment("lab", lab => lab
                .Scope("dc-a", dc =>
                {
                    dc.WithInterval(TimeSpan.FromSeconds(15))
                        .Variable("system")
                        .Variable("ifTable", ifTable => ifTable.WithInterval(TimeSpan.FromMinutes(1)))
                        .Target("core-1", "10.0.0.1", core => core.WithCommunity("public"));
                    dc.Targets.Add(new SnmpTargetOptions { Address = "10.0.7.1", Tags = { ["rack"] = "7" } });   // a row with no name
                    dc.Targets.Add(new SnmpTargetOptions { Address = "10.0.7.2", Tags = { ["rack"] = "7" } });
                })
                .Scope("campus", campus => campus
                    .Discover("10.20.0.0/16", discover => discover.WithCommunity("public"))));
        #endregion
        return configuration;
    }

    [ConfigurationExample("config-file-variables")]
    public static FathomConfiguration Variables()
    {
        #region config-file-variables
        FathomConfiguration configuration = new FathomConfiguration()
            .Environment("lab", lab => lab
                .Variable("system")                                                        // everything in lab watches this
                .Scope("east", east => east
                    .Variable("ifTable", ifTable => ifTable.WithInterval(TimeSpan.FromMinutes(1)))   // ... and everything in east watches this too
                    .Target("core-2", "10.0.0.2", core => core
                        .Variable("ifTable", ifTable => ifTable.WithInterval(TimeSpan.FromSeconds(5)))   // one branch, re-paced, not a second
                        .Variable("1.3.6.1.4.1"))));                                       // and one more, added
        #endregion
        return configuration;
    }

    [ConfigurationExample("config-file-channels")]
    public static FathomConfiguration Channels()
    {
        #region config-file-channels
        FathomConfiguration configuration = new FathomConfiguration()
            .Channel("lab-core-1", profile => profile
                .WithAddress("127.0.0.1:18161")
                .WithCommunity("public")
                .WithChannel(channel => channel.WithTimeout(TimeSpan.FromSeconds(1))));
        #endregion
        return configuration;
    }

    [ConfigurationExample("config-file-receivers")]
    public static FathomConfiguration Receivers()
    {
        #region config-file-receivers
        FathomConfiguration configuration = new FathomConfiguration()
            .Receiver("traps", traps =>
            {
                traps.WithBind("0.0.0.0:162").WithBuffer(10000, BoundedChannelFullMode.DropOldest);
                traps.EngineIdFile = "/var/lib/fathom/traps.engine";    // v3 informs: one identity across restarts
            });
        #endregion
        return configuration;
    }

    [ConfigurationExample("config-file-agents")]
    public static FathomConfiguration Agents()
    {
        #region config-file-agents
        FathomConfiguration configuration = new FathomConfiguration()
            .Agent("sim", agent => agent
                .WithBind("0.0.0.0:161")
                .WithServes("captures/core-1.json")
                .WithCommunity("public")
                .WithWriteCommunity("private")                  // from networks Communities does not list
                .WithNetworkCommunity("10.0.0.0/8", "ops")
                .WithNetworkCommunity("0.0.0.0/0", "public")
                .WithNetworkWriteCommunity("10.0.0.0/8", "ops-rw"));   // 10/8 writes with ops-rw; 0/0 is read-only
        #endregion
        return configuration;
    }

    [ConfigurationExample("config-file-watches")]
    public static FathomConfiguration Watches()
    {
        #region config-file-watches
        FathomConfiguration configuration = new FathomConfiguration()
            .Watch("system", system => system
                .WithInterval(TimeSpan.FromMinutes(5))
                .WithObjects("sysUpTime", "sysName"))            // assigned nowhere: every device
            .Watch("core-ifs", ifs => ifs
                .WithInterval(TimeSpan.FromSeconds(30))
                .WithObjects("ifTable")
                .Where("Tag(\"role\") == \"core\"")              // the devices it selects
                .Rule("Object.Name == \"ifOperStatus.1\" && Value.ToInt64() == 2", LogLevel.Warning, "port 1 went down"))
            .Watch("wan-slow", wan => wan
                .WithInterval(TimeSpan.FromMinutes(15))
                .WithObjects("ifHCInOctets", "ifHCOutOctets"))
            .Environment("acme", acme => acme
                .Scope("branch", branch => branch
                    .WithWatches("wan-slow")                     // associated here
                    .Target("branch-1", "10.50.0.1")));
        #endregion
        return configuration;
    }

    [ConfigurationExample("config-file-sinks")]
    public static FathomConfiguration Sinks()
    {
        #region config-file-sinks
        FathomConfiguration configuration = new FathomConfiguration()
            .Sink("audit", audit => audit
                .WithKind("log")
                .Where("Object.Name == \"ifOperStatus.1\"")
                .WithSetting("Level", "Warning"))
            .Sink("history", history => history
                .WithKind("store")
                .Where("Object.Name.StartsWith(\"if\")")
                .WithSetting("BatchSize", "500")
                .WithSetting("FlushInterval", "30s"))
            .Sink("odd", odd => odd
                .WithKind("spikes")
                .WithSetting("Confidence", "99")
                .WithSetting("History", "60")
                .WithSetting("Rates", true));
        #endregion
        return configuration;
    }

    [ConfigurationExample("config-file-api")]
    public static FathomConfiguration Api()
    {
        #region config-file-api
        FathomConfiguration configuration = new FathomConfiguration()
            .WithApi(api =>
            {
                api.Path = "/snmp";
                api.Writable = true;                                     // PUT /configuration/{key} writes
                api.AuthorizationPolicy = "snmp-operators";              // a policy the host defines in code
            });
        #endregion
        return configuration;
    }

    [ConfigurationExample("config-file-store")]
    public static FathomConfiguration Store()
    {
        #region config-file-store
        FathomConfiguration configuration = new FathomConfiguration()
            .WithStore(store =>
            {
                store.BatchSize = 500;
                store.FlushInterval = TimeSpan.FromSeconds(15);
                store.Retention = TimeSpan.FromDays(30);
            });
        #endregion
        return configuration;
    }

    [ConfigurationExample("config-file-agentx")]
    public static FathomConfiguration AgentX()
    {
        #region config-file-agentx
        FathomConfiguration configuration = new FathomConfiguration()
            .Agent("main", agent => agent.WithBind("0.0.0.0:161").WithServes("captures/main.json").WithCommunity("public"))
            .WithAgentX(agentx =>
            {
                agentx.Master = new SnmpAgentXMasterOptions { Agent = "main" };   // Listen: unix:/var/agentx/master, as snmpd's
                agentx.Subagents["ups"] = new SnmpAgentXSubagentOptions
                {
                    Master = "tcp:snmpd.example.net:705",
                    Serves = "captures/ups.json",
                    Subtrees = { "upsMIB" },
                };
            });
        #endregion
        return configuration;
    }
}
