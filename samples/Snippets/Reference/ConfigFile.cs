// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Polly;

namespace Snippets.Reference;

// docfx/articles/reference/config-file.md: the config's every key; one graph, two faces.
internal static class ConfigFile
{
    public static async Task TwoFacesAsync(string[] args, IConfiguration config)
    {
        #region config-file-two-faces
        // Fathom reads the host's own configuration, its Fathom section, followed as the host reloads it.
        HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);
        builder.Services.AddFathom();

        // Or a config given explicitly (its Fathom section is read); or one in code; or a hashtable from a shell.
        await using FathomHost fathom = FathomHost.From(config);
        #endregion
    }

    [ConfigurationExample("config-file-top-level")]
    public static FathomConfig TopLevel()
    {
        #region config-file-top-level
        FathomConfig config = new FathomConfig()
            .Environment("lab", lab => lab
                .WithInterval(TimeSpan.FromSeconds(30))
                .WithTimeout(TimeSpan.FromSeconds(2))
                .WithRetries(1)
                .Variable("sysUpTime", system => system.WithObjects("sysName"))   // what every target in lab pulls
                .Scope("dc-a", dc => dc.Target("core-1", "10.0.0.1")))
            .Watch("system", system => system.Where("Object.Name == \"sysUpTime\""));
        #endregion
        return config;
    }

    [ConfigurationExample("config-file-telemetry")]
    public static FathomConfig Telemetry()
    {
        #region config-file-telemetry
        FathomConfig config = new FathomConfig()
            .WithTelemetry(telemetry => telemetry.PerDevice = true);
        #endregion
        return config;
    }

    [ConfigurationExample("config-file-exchange")]
    public static FathomConfig Exchange()
    {
        #region config-file-exchange
        FathomConfig config = new FathomConfig()
            .WithExchange(exchange =>
            {
                exchange.Sockets = 4;
                exchange.InFlight = 16384;
                exchange.Queue = 4096;
                exchange.ReceiveBuffer = 8388608;
            });
        #endregion
        return config;
    }

    [ConfigurationExample("config-file-logging")]
    public static FathomConfig Logging()
    {
        #region config-file-logging
        FathomConfig config = new FathomConfig()
            .WithLogging(logging => logging
                .WithLevel(LogLevel.Information)
                .WithKind(FathomLogKind.Wire, LogLevel.Debug)
                .WithProvider("Console", LogLevel.Warning)
                .WithBuffer(LogLevel.Debug));
        #endregion
        return config;
    }

    [ConfigurationExample("config-file-security")]
    public static FathomConfig Security()
    {
        #region config-file-security
        FathomConfig config = new FathomConfig()
            .AddUser("ops", AuthProtocol.HmacSha1, "ops-auth-passphrase", PrivProtocol.Aes128, "ops-priv-passphrase");
        #endregion
        return config;
    }

    [ConfigurationExample("config-file-identify")]
    public static FathomConfig Identify()
    {
        #region config-file-identify
        FathomConfig config = new FathomConfig()
            .WithIdentify(every: TimeSpan.FromHours(1), hops: 2);
        #endregion
        return config;
    }

    [ConfigurationExample("config-file-mibs")]
    public static FathomConfig Mibs()
    {
        #region config-file-mibs
        FathomConfig config = new FathomConfig()
            .WithMibs(mibs =>
            {
                mibs.Directories.Add("/usr/share/snmp/mibs");
                mibs.Directories.Add("vendors/**/*-MIB");
                mibs.Modules.Add("mibs/ACME-MIB.mib");
                mibs.Settle = TimeSpan.FromSeconds(5);
            });
        #endregion
        return config;
    }

    [ConfigurationExample("config-file-policies")]
    public static FathomConfig Policies()
    {
        #region config-file-policies
        FathomConfig config = new FathomConfig()
            .AddUser("ops", AuthProtocol.HmacSha1, "ops-auth-passphrase", PrivProtocol.Aes128, "ops-priv-passphrase")
            .Policy("v3-for-core", policy => policy
                .Where("Tag(\"role\") == \"core\"")
                .Modify(set => set.WithUser("ops")))                  // a user Security declares
            .Policy("cisco-detail", policy => policy
                .Where("Tag(\"vendor\") == \"cisco\"")
                .Append(add => add.Variable("cpmCPUTotalTable").WithTags("detail=full")))
            .Policy("no-v1", policy => policy
                .Where("Version == \"V1\"")
                .Deny())
            .Policy("seen", policy => policy
                .Where("In(\"10.99.0.0/16\")")
                .Audit("a device in the quarantine range", LogLevel.Warning))
            .Policy("port-down", policy => policy                 // reacts to what the device reports
                .Observing("Object.Name == \"ifOperStatus.1\" && Value == 2")
                .WithHolds(TimeSpan.FromMinutes(5))
                .Modify(set => set.WithInterval(TimeSpan.FromSeconds(10))))
            .Environment("acme", acme => acme
                .Assign("no-v1", "cisco-detail", "seen", "port-down") // in force beneath the environment, and nowhere else
                .Scope("hq", hq => hq
                    .Assign("v3-for-core")                            // and beneath hq
                    .Target("lab-1", "10.40.9.1", lab => lab.Exempt("no-v1"))));
        #endregion
        return config;
    }

    [ConfigurationExample("config-file-environments")]
    public static FathomConfig Environments()
    {
        #region config-file-environments
        FathomConfig config = new FathomConfig()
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
        return config;
    }

    [ConfigurationExample("config-file-scopes")]
    public static FathomConfig Scopes()
    {
        #region config-file-scopes
        FathomConfig config = new FathomConfig()
            .Environment("lab", lab => lab
                .Scope("dc-a", dc =>
                {
                    dc.WithInterval(TimeSpan.FromSeconds(15))
                        .Variable("system")
                        .Variable("ifTable", ifTable => ifTable.WithInterval(TimeSpan.FromMinutes(1)))
                        .Target("core-1", "10.0.0.1", core => core.WithCommunity("public"));
                    dc.Targets["10.0.7.1"] = new SnmpTargetOptions { Tags = { ["rack"] = "7" } };   // keyed by its address: the key is its name too
                    dc.Targets["10.0.7.2"] = new SnmpTargetOptions { Tags = { ["rack"] = "7" } };
                })
                .Scope("campus", campus => campus
                    .Discover("10.20.0.0/16", discover => discover.WithCommunity("public"))));
        #endregion
        return config;
    }

    [ConfigurationExample("config-file-resilience")]
    public static FathomConfig ResiliencePipelines()
    {
        #region config-file-resilience
        FathomConfig config = new FathomConfig()
            .Resilience("fragile", fragile =>
            {
                fragile.Retry = new() { MaxRetryAttempts = 4, BackoffType = DelayBackoffType.Exponential, Delay = TimeSpan.FromMilliseconds(200) };
                fragile.Timeout = new() { Timeout = TimeSpan.FromSeconds(10) };
            })
            .Environment("lab", lab => lab
                .Scope("dc-a/rack-4", rack => rack
                    .WithResilience("fragile")                                       // every device in rack-4 goes through it
                    .Target("edge-1", "10.0.4.1")));
        #endregion
        return config;
    }

    [ConfigurationExample("config-file-scope-paths")]
    public static FathomConfig ScopePaths()
    {
        #region config-file-scope-paths
        FathomConfig config = new FathomConfig()
            .Environment("lab", lab => lab
                .Scope("dc-a", dc => dc.WithInterval(TimeSpan.FromSeconds(30)))
                .Scope("dc-a/rack-4", rack => rack                                   // the scope rack-4, inside dc-a
                    .WithTimeout(TimeSpan.FromSeconds(1))
                    .Target("core-1", "10.0.4.1")));
        #endregion
        return config;
    }

    [ConfigurationExample("config-file-variables")]
    public static FathomConfig Variables()
    {
        #region config-file-variables
        FathomConfig config = new FathomConfig()
            .Environment("lab", lab => lab
                .Variable("system")                                                        // everything in lab pulls this
                .Scope("east", east => east
                    .Variable("ifTable", ifTable => ifTable.WithInterval(TimeSpan.FromMinutes(1)))   // ... and everything in east pulls this too
                    .Target("core-2", "10.0.0.2", core => core
                        .Variable("ifTable", ifTable => ifTable.WithInterval(TimeSpan.FromSeconds(5)))   // one branch, re-paced, not a second
                        .Variable("1.3.6.1.4.1"))));                                       // and one more, added
        #endregion
        return config;
    }

    [ConfigurationExample("config-file-targets")]
    public static FathomConfig Targets()
    {
        #region config-file-targets
        FathomConfig config = new FathomConfig()
            .Target("lab-core-1", "127.0.0.1:18161", target => target
                .WithCommunity("public")
                .WithTimeout(TimeSpan.FromSeconds(1)));
        #endregion
        return config;
    }

    [ConfigurationExample("config-file-agents")]
    public static FathomConfig Agents()
    {
        #region config-file-agents
        FathomConfig config = new FathomConfig()
            .Agent("sim", agent => agent
                .WithBind("0.0.0.0:161")
                .WithServes("captures/core-1.json")
                .WithCommunity("public")
                .WithWriteCommunity("private")                  // from networks Communities does not list
                .WithNetworkCommunity("10.0.0.0/8", "ops")
                .WithNetworkCommunity("0.0.0.0/0", "public")
                .WithNetworkWriteCommunity("10.0.0.0/8", "ops-rw"));   // 10/8 writes with ops-rw; 0/0 is read-only
        #endregion
        return config;
    }

    [ConfigurationExample("config-file-watches")]
    public static FathomConfig Watches()
    {
        #region config-file-watches
        FathomConfig config = new FathomConfig()
            .Environment("acme", acme => acme
                .Variable("ifTable", ifs => ifs.WithInterval(TimeSpan.FromSeconds(30)))   // pulled from every target in acme
                .Scope("branch", branch => branch
                    .Variable("ifHCInOctets", wan => wan
                        .WithObjects("ifHCOutOctets")
                        .WithInterval(TimeSpan.FromMinutes(15)))  // pulled here only
                    .Target("branch-1", "10.50.0.1")))
            .Watch("core-ifs", ifs => ifs
                .Where("Target.StartsWith(\"core-\")")           // the samples it subscribes to
                .Rule("Object.Name == \"ifOperStatus.1\" && Value == 2", LogLevel.Warning, "port 1 went down"));
        #endregion
        return config;
    }

    [ConfigurationExample("config-file-secrets")]
    public static FathomConfig Secrets()
    {
        #region config-file-secrets
        FathomConfig config = new FathomConfig()
            .SecretStore("ops", ops => ops
                .WithKind("files")
                .WithSetting("Path", "/run/secrets"))
            .AddUser("ops", AuthProtocol.HmacSha256, "secret://ops/core-routers/auth")   // the file /run/secrets/core-routers__auth
            .Environment("lab", lab => lab.WithCommunity("secret://ops/lab"));
        #endregion
        return config;
    }

    [ConfigurationExample("config-file-sinks")]
    public static FathomConfig Sinks()
    {
        #region config-file-sinks
        FathomConfig config = new FathomConfig()
            .Watch("ports", ports => ports
                .Where("Object.Name.StartsWith(\"if\")")
                .WithSinks("audit", "history", "odd"))               // a sink is fed by the watches that name it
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
        return config;
    }
}
