// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Fathom.Secrets.Tests;

/// <summary><b>What every operating system's store does the same</b>, run against the one this machine has.</summary>
public sealed class SystemStoreTests(SystemStore system)
{
    private FathomSecretVault Vault(Dictionary<string, string>? settings = null) => FathomSecretVault.Open(FathomSystemSecrets.Kind, settings ?? system.Fresh());

    private static FathomConfig Config(Dictionary<string, string> settings, params (string Key, string Value)[] more)
        => FathomConfig.Bind(Configuration(settings, more));

    private static IConfiguration Configuration(Dictionary<string, string> settings, params (string Key, string Value)[] more)
        => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Secrets:ops:Kind"] = FathomSystemSecrets.Kind,
            ["Environments:lab:Community"] = "secret://ops/core-routers/community",
            ["Environments:lab:Targets:core-1:Address"] = "127.0.0.1",
        }).AddInMemoryCollection(settings.Select(said => KeyValuePair.Create($"Secrets:ops:Settings:{said.Key}", (string?)said.Value)))
            .AddInMemoryCollection(more.Select(said => KeyValuePair.Create(said.Key, (string?)said.Value))).Build();

    [Fact]
    public void A_secret_is_saved_read_listed_and_removed()
    {
        Dictionary<string, string> settings = system.Fresh();
        FathomSecretVault vault = Vault(settings);
        Assert.Empty(vault.Names());
        Assert.Null(vault.Get("core-routers/auth"));
        Assert.False(vault.Remove("core-routers/auth"));

        vault.Set("core-routers/auth", "auth-pass-2026");
        vault.Set("core-routers/priv", "priv-pass-2026");

        // By another who opens it, as a config does: nothing is kept in the object.
        Assert.Equal("auth-pass-2026", Vault(settings).Get("core-routers/auth"));
        Assert.Equal(["core-routers/auth", "core-routers/priv"], Vault(settings).Names());
        Assert.True(vault.Remove("core-routers/auth"));
        Assert.Null(vault.Get("core-routers/auth"));
        Assert.Equal(["core-routers/priv"], vault.Names());
    }

    [Fact]
    public void Saving_again_replaces_it()
    {
        FathomSecretVault vault = Vault();
        vault.Set("lab", "first");
        vault.Set("lab", "second");

        Assert.Equal("second", vault.Get("lab"));
        Assert.Equal(["lab"], vault.Names());
    }

    [Theory]
    [InlineData(" spaces kept ")]
    [InlineData("pässwörd-密碼-🔑")]
    [InlineData("%s%n$HOME`id`\"'\\;--")]
    [InlineData("a\tb")]
    public void A_secret_comes_back_as_it_was_given(string secret)
    {
        FathomSecretVault vault = Vault();
        vault.Set("lab/üñí code %s", secret);

        Assert.Equal(secret, vault.Get("lab/üñí code %s"));
        Assert.Equal(["lab/üñí code %s"], vault.Names());
    }

    [Fact]
    public void A_long_secret_comes_back_whole()
    {
        FathomSecretVault vault = Vault();
        string secret = new('x', 100_000);
        vault.Set("long", secret);
        Assert.Equal(secret, vault.Get("long"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("two\nlines")]
    [InlineData("two\rlines")]
    [InlineData("cut\0short")]
    [InlineData("secret://ops/another")]
    [InlineData("enc.v1.AAAA")]
    public void What_a_config_could_not_use_is_refused_without_saying_it(string secret)
    {
        FathomSecretVault vault = Vault();
        ArgumentException refused = Assert.Throws<ArgumentException>(() => vault.Set("lab", secret));
        if (secret.Length > 0) Assert.DoesNotContain(secret, refused.Message, StringComparison.Ordinal);
        Assert.Empty(vault.Names());
    }

    [Theory]
    [InlineData("")]
    [InlineData("/lab")]
    [InlineData("lab/")]
    [InlineData("core//auth")]
    [InlineData("core:auth")]
    [InlineData("core/\u001b[2Jauth")]
    [InlineData("core\0auth")]
    [InlineData("core/\u202Ehtua")]
    public void A_name_no_reference_could_say_is_refused(string name)
    {
        FathomSecretVault vault = Vault();
        Assert.Throws<ArgumentException>(() => vault.Set(name, "a-secret"));
        Assert.Throws<ArgumentException>(() => vault.Get(name));
        Assert.Throws<ArgumentException>(() => vault.Remove(name));
        Assert.Empty(vault.Names());
    }

    [Fact]
    public void Half_a_character_is_refused_and_not_replaced()
    {
        // Built here: an attribute holds its text as UTF-8, which has no such thing.
        string half = "half " + '\uD83D';
        FathomSecretVault vault = Vault();
        Assert.Throws<ArgumentException>(() => vault.Set("lab", half));
        Assert.Throws<ArgumentException>(() => vault.Set(half, "a-secret"));
        Assert.Empty(vault.Names());
    }

    [Fact]
    public void Two_stores_do_not_see_each_others()
    {
        FathomSecretVault one = Vault(), other = Vault();
        one.Set("lab", "of one");
        other.Set("lab", "of the other");
        Assert.True(other.Remove("lab"));
        Assert.Equal("of one", one.Get("lab"));
    }

    [Fact]
    public async Task Many_saved_at_once_are_all_there()
    {
        Dictionary<string, string> settings = system.Fresh();
        await Parallel.ForEachAsync(Enumerable.Range(0, 24), TestContext.Current.CancellationToken, (i, _) =>
        {
            Vault(settings).Set($"device-{i:00}/auth", $"secret-{i}");
            return ValueTask.CompletedTask;
        });

        FathomSecretVault vault = Vault(settings);
        Assert.Equal(24, vault.Names().Count);
        for (int i = 0; i < 24; i++) Assert.Equal($"secret-{i}", vault.Get($"device-{i:00}/auth"));
    }

    [Fact]
    public async Task A_config_reads_what_was_saved_and_a_missing_one_is_named()
    {
        Dictionary<string, string> settings = system.Fresh();
        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => FathomHost.From(Configuration(settings), services => services.AddFathomSystemSecrets()));
        Assert.Contains($"the store 'ops' ({FathomSystemSecrets.Kind}) has no secret 'core-routers/community'", refused.Message, StringComparison.Ordinal);

        Vault(settings).Set("core-routers/community", "community-2026");
        await using FathomHost fathom = FathomHost.From(Configuration(settings), services => services.AddFathomSystemSecrets());
        Assert.Equal("community-2026", fathom.Environments.Targets["core-1"].Target.Community.Reveal());
    }

    [Fact]
    public void The_list_says_what_is_saved_and_what_is_referred_to()
    {
        Dictionary<string, string> settings = system.Fresh();
        FathomConfig config = Config(settings, ("Secrets:elsewhere:Kind", "environment"));
        FathomSecretVault vault = FathomSecretVault.Open(config, "ops");
        vault.Set("left-over", "old");

        IReadOnlyList<FathomSecretEntry> entries = FathomSecretVault.List(config);

        Assert.Equal(["secret://ops/core-routers/community", "secret://ops/left-over"], entries.Select(entry => entry.Reference.ToString()));
        Assert.Equal([(false, true), (true, false)], entries.Select(entry => (entry.Saved, entry.Used)));
    }

    [Fact]
    public void A_config_opens_only_stores_it_declares_for_secrets_it_may_read()
    {
        FathomConfig config = Config(system.Fresh(), ("Secrets:ops:Allow:0", "core-routers/*"), ("Secrets:elsewhere:Kind", "environment"));

        Assert.NotNull(FathomSecretVault.Open(config, new FathomSecretReference("ops", "core-routers/auth")));
        Assert.Contains("Allow", Assert.Throws<InvalidOperationException>(() => FathomSecretVault.Open(config, new FathomSecretReference("ops", "servers/auth"))).Message, StringComparison.Ordinal);
        Assert.Contains("declares no store 'nowhere'", Assert.Throws<InvalidOperationException>(() => FathomSecretVault.Open(config, "nowhere")).Message, StringComparison.Ordinal);
        Assert.Contains("its own tool", Assert.Throws<InvalidOperationException>(() => FathomSecretVault.Open(config, "elsewhere")).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_setting_that_is_not_the_kinds_is_refused()
        => Assert.Contains("Settings:Scop is not a setting", Assert.Throws<InvalidOperationException>(
            () => FathomSecretVault.Open(FathomSystemSecrets.Kind, new Dictionary<string, string> { ["Scop"] = "LocalMachine" })).Message, StringComparison.Ordinal);

    [Fact]
    public void Another_systems_kind_is_refused_naming_this_ones()
    {
        foreach (string kind in FathomSystemSecrets.Kinds.Where(kind => kind != FathomSystemSecrets.Kind))
            Assert.Contains($"its own is '{FathomSystemSecrets.Kind}'", Assert.Throws<PlatformNotSupportedException>(() => FathomSecretVault.Open(kind)).Message, StringComparison.Ordinal);
    }
}
