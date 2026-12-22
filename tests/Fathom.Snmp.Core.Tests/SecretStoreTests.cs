// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Text.Json;
using Fathom.Snmp;
using Fathom.Tests;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A configuration names a secret instead of holding it.</b> <c>secret://store/path</c> stands wherever a secret may:
/// the store is declared under <c>Secrets</c>, its kind is any configuration provider, the value is read when a target,
/// a user or an agent is made, and everything a reader is shown carries the reference.
/// </summary>
public sealed class SecretStoreTests
{
    private const string Ku = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";

    /// <summary>A vault in memory, which counts how often it is asked and may refuse to answer.</summary>
    private sealed class Vault : ConfigurationProvider, IConfigurationSource
    {
        public Dictionary<string, string?> Held { get; } = new(StringComparer.OrdinalIgnoreCase)
        {
            ["level"] = "level-secret",
            ["row"] = "row-secret",
            ["policy"] = "policy-secret",
            ["found"] = "found-secret",
            ["core-routers:auth"] = "auth-pass-2026",
            ["core-routers:priv"] = "priv-pass-2026",
            ["core-routers:ku"] = Ku,
            ["blank"] = "",
            ["nested"] = "secret://ops/row",
        };

        public int Asked { get; private set; }
        public Exception? Down { get; set; }
        public IReadOnlyCollection<string> Keys { get; private set; } = [];

        public IConfigurationProvider Build(IConfigurationBuilder builder) => this;

        public override void Load()
        {
            Asked++;
            if (Down is not null) throw Down;
            Data = new Dictionary<string, string?>(Held, StringComparer.OrdinalIgnoreCase);
        }

        public Action<IServiceCollection> Registered => services => services.AddFathomSecretStore("memory", (builder, store) =>
        {
            Keys = store.Keys;
            builder.Add(this);
        });
    }

    private static Dictionary<string, string?> Lab(params (string Key, string? Value)[] more)
    {
        var keys = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["Secrets:ops:Kind"] = "memory",
            ["Environments:lab:Targets:own:Address"] = "127.0.0.2",
            ["Environments:lab:Targets:own:Community"] = "secret://ops/row",
        };
        foreach ((string key, string? value) in more) keys[key] = value;
        return keys;
    }

    private static IConfigurationRoot Built(Dictionary<string, string?> keys) => new ConfigurationBuilder().AddInMemoryCollection(keys).Build();

    private static FathomContext Context(Vault vault, params (string Key, string? Value)[] more) => FathomContext.From(Built(Lab(more)), vault.Registered);

    [Fact]
    public async Task A_reference_is_read_wherever_a_secret_may_stand_and_the_store_is_asked_once()
    {
        var vault = new Vault();
        await using FathomContext context = Context(vault,
            ("Environments:lab:Community", "secret://ops/level"),
            ("Environments:lab:Targets:inherits:Address", "127.0.0.1"),
            ("Environments:lab:Targets:policed:Address", "127.0.0.3"),
            ("Environments:lab:Targets:policed:Policies:0", "rotated"),
            ("Policies:rotated:Effect", "Modify"),
            ("Policies:rotated:Set:Community", "secret://ops/policy"),
            ("Environments:lab:Targets:words:Address", "127.0.0.4"),
            ("Environments:lab:Targets:words:User", "words"),
            ("Environments:lab:Targets:keys:Address", "127.0.0.5"),
            ("Environments:lab:Targets:keys:User", "keys"),
            ("Security:Users:0:Name", "words"),
            ("Security:Users:0:Auth", "HmacSha256"),
            ("Security:Users:0:AuthPassword", "secret://ops/core-routers/auth"),
            ("Security:Users:0:Priv", "Aes128"),
            ("Security:Users:0:PrivPassword", "secret://ops/core-routers/priv"),
            ("Security:Users:1:Name", "keys"),
            ("Security:Users:1:Auth", "HmacSha256"),
            ("Security:Users:1:AuthKey", "secret://OPS/core-routers/ku"));

        SnmpTarget Target(string name) => context.Environments.Targets[name].Target;
        Assert.Equal("level-secret", Target("inherits").Community.Reveal());
        Assert.Equal("row-secret", Target("own").Community.Reveal());
        Assert.Equal("policy-secret", Target("policed").Community.Reveal());
        Assert.Equal("auth-pass-2026", Target("words").User!.AuthPassword.Reveal());
        Assert.Equal("priv-pass-2026", Target("words").User!.PrivPassword.Reveal());
        Assert.Equal(Ku, Target("keys").User!.AuthKey.Reveal());
        Assert.Equal("auth-pass-2026", context.Services.GetRequiredService<IUsmUserStore>().GetUsers()["words"].AuthPassword.Reveal());
        Assert.Equal(1, vault.Asked);
        Assert.Equal(["core-routers:auth", "core-routers:ku", "core-routers:priv", "level", "policy", "row"], vault.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task An_agent_answers_the_community_it_refers_to()
    {
        var vault = new Vault();
        IServiceCollection collection = new ServiceCollection();
        vault.Registered(collection);
        collection.AddFathom(snmp => snmp.SecretStore("ops", store => store.WithKind("memory")));
        collection.AddSnmpAgent("sim", _ => new SnmpAgent(SnmpVariableSet.From([new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("sim"u8.ToArray()))], SnmpMib.Default)), agent =>
        {
            agent.Bind = "127.0.0.1:0";
            agent.Communities["127.0.0.0/8"] = "secret://ops/row";
        });
        await using ServiceProvider services = collection.BuildValidated();
        ISnmpListener listener = services.GetRequiredService<ISnmpAgentHostFactory>().Create("sim");
        await using var exchange = new UdpSnmpExchange();
        await using var channel = new SnmpChannel(
            new SnmpTarget { Name = "sim", EndPoint = listener.EndPoint, Community = "row-secret", Retries = 0, Timeout = TimeSpan.FromSeconds(10) }, exchange, new BerSnmpCodec());

        Assert.Equal("sim", (await channel.GetVariablesAsync([SnmpMib.Default.Reference("sysName.0")])).Get<string>("sysName.0"));
    }

    /// <summary>What cannot be read is refused at start, naming the key and the store, and never used as the secret.</summary>
    [Theory]
    [InlineData("secret://ops/absent", "has no secret 'absent'")]
    [InlineData("secret://ops/blank", "is empty")]
    [InlineData("secret://ops/nested", "is itself a reference")]
    [InlineData("secret://elsewhere/row", "names the store 'elsewhere', which Fathom:Secrets does not declare (it declares ops)")]
    [InlineData("secret://ops", "is not a secret reference")]
    [InlineData("secret://ops/", "is not a secret reference")]
    [InlineData("secret:///row", "is not a secret reference")]
    [InlineData("secret://ops/a//b", "is not a secret reference")]
    public void A_reference_that_cannot_be_read_is_refused_naming_its_key(string reference, string why)
    {
        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(
            () => Context(new Vault(), ("Environments:lab:Targets:own:Community", reference)));

        Assert.Contains("Fathom:Environments:lab:Targets:own:Community refers to a secret that cannot be read", refused.Message, StringComparison.Ordinal);
        Assert.Contains(why, refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_store_that_does_not_answer_is_asked_once_and_every_secret_in_it_is_named()
    {
        var vault = new Vault { Down = new IOException("the vault is sealed") };

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => Context(vault, ("Environments:lab:Community", "secret://ops/level")));

        Assert.Contains("Fathom:Environments:lab:Community refers to a secret that cannot be read: the store 'ops' (memory) cannot be read: the vault is sealed", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fathom:Environments:lab:Targets:own:Community", refused.Message, StringComparison.Ordinal);
        Assert.Equal(1, vault.Asked);
    }

    [Theory]
    [InlineData("Secrets:ops:Kind", "nowhere", "Fathom:Secrets:ops:Kind: 'nowhere' is not a registered secret store kind; the kinds here are environment, files, memory")]
    [InlineData("Secrets:ops:Kind", "", "a secret store needs a Kind")]
    [InlineData("Secrets:ops:Refresh", "00:00:00", "Fathom:Secrets:ops:Refresh: 00:00:00 is not a cadence")]
    [InlineData("Secrets:ops:Settings:Token", "secret://ops/row", "Fathom:Secrets:ops:Settings:Token: a store's settings cannot refer to a secret")]
    [InlineData("Environments:lab:Targets:own:Address", "secret://ops/row", "Fathom:Environments:lab:Targets:own:Address is not a secret, so it cannot refer to one")]
    [InlineData("Secrets:ops:Allow:0", "core-routers/*", "is not among what Fathom:Secrets:ops:Allow lets this configuration read (core-routers/*)")]
    public void A_store_or_a_reference_out_of_place_is_refused(string key, string value, string why)
    {
        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => Context(new Vault(), (key, value)));

        Assert.Contains(why, refused.Message, StringComparison.Ordinal);
    }

    /// <summary>A star is one level of a name and two are every level beneath, so a pattern lets out what it reads as and no more.</summary>
    [Fact]
    public async Task Allow_admits_the_names_its_patterns_say()
    {
        var vault = new Vault();
        vault.Held["a:b:c"] = "deep-secret";

        await using FathomContext context = Context(vault, ("Secrets:ops:Allow:0", "a/**"), ("Environments:lab:Targets:own:Community", "secret://ops/a/b/c"));

        Assert.Equal("deep-secret", context.Environments.Targets["own"].Target.Community.Reveal());
        Assert.Throws<InvalidOperationException>(() => Context(vault, ("Secrets:ops:Allow:0", "a/*"), ("Environments:lab:Targets:own:Community", "secret://ops/a/b/c")));
    }

    /// <summary>What a reader is shown says where the secret is: the views, the exports and the indexer carry the reference and never the value.</summary>
    [Fact]
    public async Task Every_view_and_export_shows_the_reference_and_never_the_value()
    {
        await using FathomContext context = Context(new Vault(), ("Environments:lab:Community", "in-the-file"));

        FathomConfiguration raw = context.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<FathomConfiguration>>().CurrentValue;
        foreach (string shown in (string[])[
            JsonSerializer.Serialize(context.Options, FathomConfigurationJson.Default.FathomConfiguration),
            JsonSerializer.Serialize(context.ToDictionary()),
            FathomConfiguration.ToRedactedJson(raw),
            FathomConfiguration.ToJson(raw)])
        {
            Assert.Contains("secret://ops/row", shown, StringComparison.Ordinal);
            Assert.DoesNotContain("row-secret", shown, StringComparison.Ordinal);
        }

        Assert.Equal("secret://ops/row", context["Environments:lab:Targets:own:Community"]);
        Assert.Equal("***", context["Environments:lab:Community"]);                                    // a secret in the file is still withheld
        Assert.DoesNotContain(context.GetEffectiveSettings("own"), setting => $"{setting}".Contains("row-secret", StringComparison.Ordinal));
    }

    /// <summary>A change that names a missing secret is refused and what was running stays; one added to the vault since is found.</summary>
    [Fact]
    public async Task A_change_is_read_from_the_store_as_it_is_then()
    {
        var vault = new Vault();
        await using FathomContext context = Context(vault);

        Assert.Throws<InvalidOperationException>(() => context.Set("Environments:lab:Targets:own:Community", "secret://ops/new"));
        Assert.Equal("row-secret", context.Environments.Targets["own"].Target.Community.Reveal());

        vault.Held["new"] = "new-secret";
        context.Set("Environments:lab:Targets:own:Community", "secret://ops/new");

        Assert.True(await Eventually.TrueAsync(() => context.Environments.Targets["own"].Target.Community.Reveal() == "new-secret"));
    }

    /// <summary>A file ends its line as whoever wrote it does, whatever this machine is, and the end is not the secret's.</summary>
    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public async Task A_line_end_after_a_secret_is_not_part_of_it(string end)
    {
        using var folder = new Folder(("core__auth", "a-secret" + end));
        await using FathomContext context = FathomContext.From(Built(Lab(
            ("Secrets:ops:Kind", "files"), ("Secrets:ops:Settings:Path", folder.Path), ("Environments:lab:Targets:own:Community", "secret://ops/core/auth"))));

        Assert.Equal("a-secret", context.Environments.Targets["own"].Target.Community.Reveal());
    }

    /// <summary>A store that moves to another place is another store, though every reference to it reads the same.</summary>
    [Fact]
    public async Task A_store_that_moves_gives_its_targets_the_secret_that_is_there()
    {
        using var here = new Folder(("core__auth", "from-here\n"));
        using var there = new Folder(("core__auth", "from-there"));
        await using FathomContext context = FathomContext.From(Built(Lab(
            ("Secrets:ops:Kind", "files"), ("Secrets:ops:Settings:Path", here.Path), ("Environments:lab:Targets:own:Community", "secret://ops/core/auth"))));
        Assert.Equal("from-here", context.Environments.Targets["own"].Target.Community.Reveal());

        context.Set("Secrets:ops:Settings:Path", there.Path);

        Assert.True(await Eventually.TrueAsync(() => context.Environments.Targets["own"].Target.Community.Reveal() == "from-there"));
    }

    [Fact]
    public async Task The_environment_kind_reads_the_variables_its_prefix_names()
    {
        Environment.SetEnvironmentVariable("FATHOM_SECRETSTORETESTS_core__auth", "from-the-environment");
        try
        {
            await using FathomContext context = FathomContext.From(Built(Lab(
                ("Secrets:ops:Kind", "environment"), ("Secrets:ops:Settings:Prefix", "FATHOM_SECRETSTORETESTS_"), ("Environments:lab:Targets:own:Community", "secret://ops/core/auth"))));

            Assert.Equal("from-the-environment", context.Environments.Targets["own"].Target.Community.Reveal());
        }
        finally { Environment.SetEnvironmentVariable("FATHOM_SECRETSTORETESTS_core__auth", null); }
    }

    [Theory]
    [InlineData(null, "Settings:Path is missing")]
    [InlineData("/no/such/directory/anywhere", "cannot be read")]
    public void The_files_kind_says_what_is_wrong_with_its_directory(string? path, string why)
        => Assert.Contains(why, Assert.Throws<InvalidOperationException>(
            () => FathomContext.From(Built(Lab(("Secrets:ops:Kind", "files"), ("Secrets:ops:Settings:Path", path))))).Message, StringComparison.Ordinal);

    // ── while it runs ────────────────────────────────────────────────────────────────────────────

    private static readonly TimeSpan Every = TimeSpan.FromMinutes(5);

    private static async Task<(FathomContext Context, FakeTimeProvider Clock, FakeLogCollector Log)> StartedAsync(Vault vault, params (string Key, string? Value)[] more)
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UnixEpoch.AddYears(56));
        var log = new FakeLogCollector();
        FathomContext context = FathomContext.From(Built(Lab([("Secrets:ops:Refresh", "00:05:00"), .. more])), services =>
        {
            vault.Registered(services);
            services.AddSingleton<TimeProvider>(clock);
            services.AddLogging(logging => logging.AddProvider(new FakeLoggerProvider(log)));
        });
        await context.StartAsync();
        return (context, clock, log);
    }

    // The refresh waits on the clock, from another thread: it is moved on until what it does shows.
    private static Task<bool> UntilAsync(FakeTimeProvider clock, Func<bool> done)
        => Eventually.TrueAsync(() =>
        {
            if (done()) return true;
            clock.Advance(Every);
            return false;
        });

    [Fact]
    public async Task A_rotated_secret_reaches_the_target_that_uses_it_and_leaves_the_others_as_they_were()
    {
        var vault = new Vault();
        (FathomContext context, FakeTimeProvider clock, FakeLogCollector log) = await StartedAsync(vault,
            ("Environments:lab:Targets:other:Address", "127.0.0.3"), ("Environments:lab:Targets:other:Community", "secret://ops/level"),
            ("Environments:lab:Targets:v3:Address", "127.0.0.4"), ("Environments:lab:Targets:v3:User", "words"),
            ("Security:Users:0:Name", "words"), ("Security:Users:0:Auth", "HmacSha256"), ("Security:Users:0:AuthPassword", "secret://ops/core-routers/auth"));
        await using (context)
        {
            IFathomTargetNode other = context.Environments.Targets["other"], own = context.Environments.Targets["own"], v3 = context.Environments.Targets["v3"];

            vault.Held["row"] = "row-rotated";
            Assert.True(await UntilAsync(clock, () => context.Environments.Targets["own"].Target.Community.Reveal() == "row-rotated"));
            Assert.NotSame(own, context.Environments.Targets["own"]);
            Assert.Same(other, context.Environments.Targets["other"]);
            Assert.Same(v3, context.Environments.Targets["v3"]);

            vault.Held["core-routers:auth"] = "auth-rotated-2026";
            Assert.True(await UntilAsync(clock, () => context.Environments.Targets["v3"].Target.User!.AuthPassword.Reveal() == "auth-rotated-2026"));
            Assert.Equal("auth-rotated-2026", context.Services.GetRequiredService<IUsmUserStore>().GetUsers()["words"].AuthPassword.Reveal());
            Assert.Same(other, context.Environments.Targets["other"]);
            Assert.Contains(log.GetSnapshot(), record => record.Id.Id == 1054);
            Assert.DoesNotContain(log.GetSnapshot(), record => record.Message.Contains("rotated", StringComparison.Ordinal));      // never a value
        }
    }

    [Fact]
    public async Task A_rotated_community_is_answered_by_the_agent_that_uses_it()
    {
        var vault = new Vault();
        using var captures = new Folder(("device.json", SnmpVariableSet.From([new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("sim"u8.ToArray()))], SnmpMib.Default).ToJson()));
        string serves = System.IO.Path.Combine(captures.Path, "device.json");
        (FathomContext context, FakeTimeProvider clock, _) = await StartedAsync(vault,
            ("Agents:sim:Serves", serves), ("Agents:still:Serves", serves),
            ("Agents:sim:Bind", "127.0.0.1:0"), ("Agents:sim:Community", "secret://ops/policy"),
            ("Agents:still:Bind", "127.0.0.1:0"), ("Agents:still:Community", "secret://ops/level"));
        await using (context)
        {
            ISnmpAgentHostFactory agents = context.Services.GetRequiredService<ISnmpAgentHostFactory>();
            ISnmpListener sim = agents.Create("sim"), still = agents.Create("still");

            vault.Held["policy"] = "policy-rotated";

            Assert.True(await UntilAsync(clock, () => !ReferenceEquals(sim, agents.Create("sim"))));
            Assert.Same(still, agents.Create("still"));
        }
    }

    /// <summary>A vault that stops answering takes nothing away: what was read is in use, said once and shown by the health check until it answers.</summary>
    [Fact]
    public async Task A_store_that_stops_answering_leaves_its_secrets_in_use_and_the_health_degraded()
    {
        var vault = new Vault();
        (FathomContext context, FakeTimeProvider clock, FakeLogCollector log) = await StartedAsync(vault);
        await using (context)
        {
            HealthCheckService health = context.Services.GetRequiredService<HealthCheckService>();
            async Task<HealthReportEntry> FathomAsync() => (await health.CheckHealthAsync()).Entries[FathomHealthCheck.Name];
            Assert.Equal(HealthStatus.Healthy, (await FathomAsync()).Status);

            vault.Down = new IOException("the vault is sealed");
            int before = vault.Asked;
            Assert.True(await UntilAsync(clock, () => vault.Asked >= before + 3));
            Assert.Equal("row-secret", context.Environments.Targets["own"].Target.Community.Reveal());
            HealthReportEntry degraded = await FathomAsync();
            Assert.Equal(HealthStatus.Degraded, degraded.Status);
            Assert.Equal("the vault is sealed", degraded.Data["secrets:ops"]);
            Assert.Single(log.GetSnapshot(), record => record.Id.Id == 1052);

            vault.Down = null;
            vault.Held.Remove("row");                                                                        // answers, without it
            Assert.True(await UntilAsync(clock, () => log.GetSnapshot().Any(record => record.Id.Id == 1052 && record.Message.Contains("'row' is no longer there", StringComparison.Ordinal))));
            Assert.Equal("row-secret", context.Environments.Targets["own"].Target.Community.Reveal());

            vault.Held["row"] = "row-secret";
            Assert.True(await UntilAsync(clock, () => log.GetSnapshot().Any(record => record.Id.Id == 1053)));
            Assert.Equal(HealthStatus.Healthy, (await FathomAsync()).Status);
        }
    }

    [Fact]
    public async Task A_store_without_a_refresh_is_not_asked_again()
    {
        var vault = new Vault();
        (FathomContext context, FakeTimeProvider clock, _) = await StartedAsync(vault, ("Secrets:ops:Refresh", null));
        await using (context)
        {
            for (int i = 0; i < 20; i++)
            {
                clock.Advance(TimeSpan.FromHours(1));
                await Task.Delay(5);
            }

            context.Set("Environments:lab:Interval", "00:02:00");                                            // a change that refers to nothing new
            Assert.Equal(1, vault.Asked);
        }
    }

    private sealed class SecretSink(FathomSinkOptions options) : IFathomSink
    {
        public static List<string> Seen { get; } = [];
        public Task RunAsync(IAsyncEnumerable<SnmpVariableSample> samples, CancellationToken cancellationToken)
        {
            lock (Seen) Seen.Add($"{options.Settings["Token"]}|{options.Settings["Level"]}");
            return Task.CompletedTask;
        }
    }

    /// <summary>A sink's own words may be secrets too -- a webhook's token -- and the sink is given the secret, the configuration keeping the reference.</summary>
    [Fact]
    public async Task A_sink_setting_may_refer_to_a_secret()
    {
        var vault = new Vault();
        await using FathomContext context = FathomContext.From(Built(Lab(
            ("Environments:lab:Variables:0:Objects:0", "sysName.0"),
            ("Watches:all:Sinks:0", "hook"),
            ("Sinks:hook:Kind", "hook"), ("Sinks:hook:Settings:Token", "secret://ops/policy"), ("Sinks:hook:Settings:Level", "Warning"))), services =>
            {
                vault.Registered(services);
                services.AddSingleton(new FathomSinkKind("hook", static (_, _, options) => new SecretSink(options)));
            });

        await context.StartAsync();

        Assert.True(await Eventually.TrueAsync(() => { lock (SecretSink.Seen) return SecretSink.Seen.Contains("policy-secret|Warning"); }));
        Assert.Equal("secret://ops/policy", context["Sinks:hook:Settings:Token"]);
        Assert.Throws<InvalidOperationException>(() => context.Set("Sinks:hook:Settings:Token", "secret://ops/absent"));
    }

    /// <summary>
    /// The list the reader gathers from, held against the model: every <c>[Secret]</c> word of the options types is one a
    /// reference may stand at, so a secret added to the model and forgotten there is found here.
    /// </summary>
    [Fact]
    public void Every_secret_word_of_the_configuration_may_be_a_reference()
    {
        (Type Type, string Name)[] marked = [.. typeof(FathomConfiguration).Assembly.GetTypes()
            .Where(type => type.IsPublic && type.Name.EndsWith("Options", StringComparison.Ordinal))
            .SelectMany(type => type.GetProperties().Where(property => property.IsDefined(typeof(SecretAttribute), true)).Select(property => (property.DeclaringType!, property.Name)))
            .Distinct().OrderBy(word => $"{word.Item1.Name}.{word.Name}", StringComparer.Ordinal)];

        Assert.Equal(
            [
                "FathomDiscoverOptions.Community", "FathomLevelOptions.Community", "FathomPolicySetOptions.Community",
                "SnmpAgentOptions.Communities", "SnmpAgentOptions.Community", "SnmpAgentOptions.WriteCommunities", "SnmpAgentOptions.WriteCommunity",
                "SnmpUserOptions.AuthKey", "SnmpUserOptions.AuthPassword", "SnmpUserOptions.PrivKey", "SnmpUserOptions.PrivPassword",
            ],
            marked.Select(word => $"{word.Type.Name}.{word.Name}"));
    }

    private sealed class Folder : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("fathom-secrets-").FullName;

        public Folder(params (string Name, string Text)[] files)
        {
            foreach ((string name, string text) in files) File.WriteAllText(System.IO.Path.Combine(Path, name), text);
        }

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
