// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Fathom.Tests;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>An encrypted secret is either read or refused; it is never used as itself.</b> Everything that builds a
/// target, a user, a policy or an agent from the configuration reads its secrets through one reader: an
/// <c>enc.v1.</c> token is opened with the protector the host composed, or refused naming the key it is at. The
/// configuration keeps the token, so an export shows what the operator wrote.
/// <para>
/// Defect id C5 (September 2026 review). Its second half came later: the protector was registered and nothing called
/// it, so a community token was refused with the right passphrase composed, and a v3 user's token was used as the
/// passphrase itself.
/// </para>
/// </summary>
public class EncryptedSecretTests
{
    /// <summary>A well-formed token nothing in this process holds the credential for.</summary>
    private const string Token = "enc.v1.AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";

    /// <summary>
    /// <b>C5.</b> The dangerous half. With no protector composed, the token is not refused — it is carried
    /// through composition and becomes the literal community string the SDK puts on the wire. The device
    /// rejects it, so this reads as an authentication failure rather than as the configuration error it is,
    /// and the ciphertext of the real community travels the network in cleartext.
    /// </summary>
    [Fact]
    public void An_unreadable_encrypted_community_is_refused_rather_than_sent_as_itself()
    {
        var configuration = new FathomConfiguration()
            .Environment("lab", lab => lab.Target("core-1", "10.0.0.1:161", t => t.WithCommunity(Token)));

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => FathomContext.From(configuration));

        Assert.Contains("enc.v1.", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// <b>C5.</b> And the error must name a verb that exists. A message telling an operator to compose
    /// <c>Encrypt("…")</c> sends them looking for an API that was archived — worse than no message, because
    /// it reads as their mistake.
    /// </summary>
    [Fact]
    public void The_refusal_names_a_composition_verb_this_assembly_actually_offers()
    {
        System.Reflection.MethodInfo[] verbs = [.. typeof(SnmpServiceCollectionExtensions).GetMethods()];

        Assert.Contains(verbs, m => m.Name is "AddFathomSecretProtection" or "Encrypt");
    }

    /// <summary>
    /// <b>C5.</b> The subsystem must be reachable at all. <c>IFathomSecretProtector</c> has two implementations
    /// and is never once used as a type: no parameter, no field, no DI registration. A crypto feature that
    /// cannot be switched on is either wired up or deleted — shipping it dark is the worst of the three.
    /// </summary>
    [Fact]
    public void The_secret_protector_is_reachable_through_composition()
    {
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        services.AddFathom(snmp => snmp.Environment("lab", lab => lab.Target("core-1", "10.0.0.1:161")));

        Assert.Contains(services, d => d.ServiceType == typeof(IFathomSecretProtector));
    }

    private const string Passphrase = "correct horse battery staple";

    private static string Sealed(string secret)
    {
        using var protector = new FathomSecretProtector(Passphrase);
        return protector.ProtectToken(secret);
    }

    private static Action<IServiceCollection> With(string passphrase) => services => services.AddFathomSecretProtection(_ => passphrase);

    // Every place a secret can be written that a target, a user or an agent is made from, each a token.
    private static Dictionary<string, object?> Everywhere(string auth, string priv, string authKey, string privKey) => new()
    {
        ["Environments"] = new Dictionary<string, object?>
        {
            ["lab"] = new Dictionary<string, object?>
            {
                ["Community"] = Sealed("level"),
                ["Targets"] = new Dictionary<string, object?>
                {
                    ["inherits"] = new Dictionary<string, object?> { ["Address"] = "127.0.0.1" },
                    ["own"] = new Dictionary<string, object?> { ["Address"] = "127.0.0.2", ["Community"] = Sealed("row") },
                    ["policed"] = new Dictionary<string, object?> { ["Address"] = "127.0.0.3", ["Policies"] = new[] { "rotated" } },
                    ["words"] = new Dictionary<string, object?> { ["Address"] = "127.0.0.4", ["User"] = "words" },
                    ["keys"] = new Dictionary<string, object?> { ["Address"] = "127.0.0.5", ["User"] = "keys" },
                },
            },
        },
        ["Policies"] = new Dictionary<string, object?>
        {
            ["rotated"] = new Dictionary<string, object?> { ["Effect"] = "Modify", ["Set"] = new Dictionary<string, object?> { ["Community"] = Sealed("policy") } },
        },
        ["Security"] = new Dictionary<string, object?>
        {
            ["Users"] = new object[]
            {
                new Dictionary<string, object?> { ["Name"] = "words", ["Auth"] = "HmacSha256", ["AuthPassword"] = Sealed(auth), ["Priv"] = "Aes128", ["PrivPassword"] = Sealed(priv) },
                new Dictionary<string, object?> { ["Name"] = "keys", ["Auth"] = "HmacSha256", ["AuthKey"] = Sealed(authKey), ["Priv"] = "Aes128", ["PrivKey"] = Sealed(privKey) },
            },
        },
    };

    private static readonly string Ku = new('A', 64);

    /// <summary>With the passphrase the export used, every token is the secret it was made from, wherever it is written.</summary>
    [Fact]
    public async Task Every_encrypted_secret_is_opened_with_the_composed_passphrase()
    {
        await using FathomContext context = FathomContext.From(Everywhere("auth-pass-2026", "priv-pass-2026", Ku, Ku), With(Passphrase));

        SnmpTarget Target(string name) => context.Environments.Targets[name].Target;
        Assert.Equal("level", Target("inherits").Community.Reveal());
        Assert.Equal("row", Target("own").Community.Reveal());
        Assert.Equal("policy", Target("policed").Community.Reveal());
        Assert.Equal("auth-pass-2026", Target("words").User!.AuthPassword.Reveal());
        Assert.Equal("priv-pass-2026", Target("words").User!.PrivPassword.Reveal());
        Assert.Equal(Ku, Target("keys").User!.AuthKey.Reveal());
        Assert.Equal(Ku, Target("keys").User!.PrivKey.Reveal());

        // The store an agent, a receiver, the command line and the cmdlets take a user from, and a channel by name.
        Assert.Equal("auth-pass-2026", context.Services.GetRequiredService<IUsmUserStore>().GetUsers()["words"].AuthPassword.Reveal());
        await using ISnmpChannel channel = context.Services.GetRequiredService<ISnmpChannelFactory>().Create("own");
        Assert.Equal("row", channel.Target.Community.Reveal());
        Assert.NotEmpty(context.GetEffectiveSettings("own"));
    }

    /// <summary>The configuration keeps what the operator wrote: an export with its secrets carries the token, not what it opens to.</summary>
    [Fact]
    public async Task An_opened_secret_stays_a_token_in_the_configuration()
    {
        string token = Sealed("row");
        await using FathomContext context = FathomContext.From(
            new FathomConfiguration().Environment("lab", lab => lab.Target("own", "127.0.0.2", t => t.WithCommunity(token))), With(Passphrase));

        Assert.Equal("row", context.Environments.Targets["own"].Target.Community.Reveal());
        Assert.Equal(token, context.Services.GetRequiredService<IOptionsMonitor<FathomConfiguration>>().CurrentValue.Environments["lab"].Targets["own"].Community);
    }

    /// <summary>
    /// What nothing composed can open is refused naming where it is: before a socket is opened, and never used as
    /// the secret. A v3 user's token was; the ciphertext became the passphrase and every exchange failed to authenticate.
    /// </summary>
    [Theory]
    [InlineData("Environments:lab:Community")]
    [InlineData("Environments:lab:Scopes:dc:Community")]
    [InlineData("Environments:lab:Targets:core-1:Community")]
    [InlineData("Environments:lab:Discover:Community")]
    [InlineData("Policies:rotated:Set:Community")]
    [InlineData("Security:Users:0:AuthPassword")]
    [InlineData("Security:Users:0:AuthKey")]
    [InlineData("Security:Users:0:PrivPassword")]
    [InlineData("Security:Users:0:PrivKey")]
    [InlineData("Agents:sim:Community")]
    [InlineData("Agents:sim:WriteCommunity")]
    [InlineData("Agents:sim:Communities:10.0.0.0/8")]
    [InlineData("Agents:sim:WriteCommunities:10.0.0.0/8")]
    public void A_secret_nothing_can_open_is_refused_naming_its_key(string key)
    {
        var keys = new Dictionary<string, string?>
        {
            ["Environments:lab:Targets:core-1:Address"] = "127.0.0.1",
            ["Environments:lab:Discover:Service"] = "_snmp._udp.lab",
            ["Policies:rotated:Effect"] = "Modify",
            ["Policies:rotated:Set:Retries"] = "1",
            ["Security:Users:0:Name"] = "ops",
            ["Security:Users:0:Auth"] = "HmacSha256",
            ["Security:Users:0:AuthPassword"] = "auth-pass-2026",
            ["Security:Users:0:Priv"] = "Aes128",
            ["Security:Users:0:PrivPassword"] = "priv-pass-2026",
            ["Agents:sim:Bind"] = "127.0.0.1:0",
            [key] = Token,
        };

        foreach (Action<IServiceCollection>? composed in new[] { null, With("another passphrase") })
        {
            InvalidOperationException refused = Assert.Throws<InvalidOperationException>(
                () => FathomContext.From(new ConfigurationBuilder().AddInMemoryCollection(keys).Build(), composed));

            Assert.Contains($"Fathom:{key} is an encrypted secret (enc.v1.) that cannot be read", refused.Message, StringComparison.Ordinal);
        }
    }

    /// <summary>A host says the same at start, through its options, and names the verb that composes a passphrase.</summary>
    [Fact]
    public async Task A_host_refuses_an_unreadable_secret_at_start()
    {
        var collection = new ServiceCollection();
        collection.AddFathom(snmp => snmp.Environment("lab", lab => lab.Target("core-1", "10.0.0.1", t => t.WithCommunity(Token))));
        await using ServiceProvider services = collection.BuildValidated();

        OptionsValidationException refused = Assert.Throws<OptionsValidationException>(
            () => services.GetRequiredService<IOptions<FathomConfiguration>>().Value);

        Assert.Contains("Fathom:Environments:lab:Targets:core-1:Community", refused.Message, StringComparison.Ordinal);
        Assert.Contains("AddFathomSecretProtection", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>A write that puts in a token this context cannot open is refused, and what was running stays.</summary>
    [Fact]
    public async Task A_change_to_a_secret_nothing_can_open_leaves_the_last_good_one()
    {
        await using FathomContext context = FathomContext.From(
            new FathomConfiguration().Environment("lab", lab => lab.Target("own", "127.0.0.2", t => t.WithCommunity(Sealed("row")))), With(Passphrase));

        Assert.Throws<InvalidOperationException>(() => context.Set("Environments:lab:Targets:own:Community", Token));

        Assert.Equal("row", context.Environments.Targets["own"].Target.Community.Reveal());
    }

    /// <summary>A followed configuration that comes to hold such a token is refused the same way, and the last good one stays.</summary>
    [Fact]
    public async Task A_followed_configuration_with_a_token_nothing_can_open_is_not_taken()
    {
        IConfigurationRoot root = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Fathom:Environments:lab:Targets:own:Address"] = "127.0.0.2",
            ["Fathom:Environments:lab:Targets:own:Community"] = Sealed("row"),
        }).Build();
        await using FathomContext context = FathomContext.From(root, With(Passphrase));

        root["Fathom:Environments:lab:Targets:own:Community"] = Token;
        root.Reload();

        Assert.True(await Eventually.TrueAsync(() => context.ConfigurationError is not null), "the change was taken");
        Assert.Contains("Fathom:Environments:lab:Targets:own:Community", context.ConfigurationError!.Message, StringComparison.Ordinal);
        Assert.Equal("row", context.Environments.Targets["own"].Target.Community.Reveal());
    }

    /// <summary>The passphrase may be a prompt, so a configuration that holds no token never asks for it.</summary>
    [Fact]
    public async Task A_configuration_without_a_token_never_asks_for_the_passphrase()
    {
        await using FathomContext context = FathomContext.From(
            new FathomConfiguration().Environment("lab", lab => lab.Target("own", "127.0.0.2", t => t.WithCommunity("row"))),
            services => services.AddFathomSecretProtection(_ => throw new InvalidOperationException("asked")));

        Assert.Equal("row", context.Environments.Targets["own"].Target.Community.Reveal());
    }

    /// <summary>An agent answers the community its token holds, and not the token.</summary>
    [Fact]
    public async Task An_agent_answers_the_community_its_token_holds()
    {
        await using ServiceProvider services = new ServiceCollection()
            .AddFathomSecretProtection(_ => Passphrase)
            .AddSnmpAgent("sim", _ => new SnmpAgent(SnmpVariableSet.From([new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("sim"u8.ToArray()))], SnmpMib.Default)), agent =>
            {
                agent.Bind = "127.0.0.1:0";
                agent.Community = Sealed("agents-own");
            })
            .Services.BuildValidated();
        ISnmpListener listener = services.GetRequiredService<ISnmpAgentHostFactory>().Create("sim");
        await using var exchange = new UdpSnmpExchange();

        SnmpChannel Speaking(string community) => new(
            new SnmpTarget { Name = "sim", EndPoint = listener.EndPoint, Community = community, Retries = 0, Timeout = TimeSpan.FromMilliseconds(600) },
            exchange, new BerSnmpCodec());

        await using (SnmpChannel right = Speaking("agents-own"))
            Assert.Equal("sim", (await right.GetVariablesAsync([SnmpMib.Default.Reference("sysName.0")])).Get<string>("sysName.0"));

        await using SnmpChannel wrong = Speaking("public");
        await Assert.ThrowsAsync<SnmpUnreachableException>(async () => await wrong.GetVariablesAsync([SnmpMib.Default.Reference("sysName.0")]));
    }

    /// <summary>Without a container, the caller hands over the protector, or a token is refused.</summary>
    [Fact]
    public void A_graph_read_without_a_container_takes_the_protector_it_is_given()
    {
        using var protector = new FathomSecretProtector(Passphrase);
        FathomConfiguration graph = FathomConfiguration.Bind(Everywhere("auth-pass-2026", "priv-pass-2026", Ku, Ku));

        Assert.Equal("row", FathomConfiguration.Declared(graph, protector).Single(target => target.Name == "own").Community.Reveal());
        Assert.Equal("auth-pass-2026", graph.Security!.ToUsers(protector)["words"].AuthPassword.Reveal());
        Assert.Throws<InvalidOperationException>(() => FathomConfiguration.Declared(graph).ToList());
        Assert.Throws<InvalidOperationException>(() => graph.Security.ToUsers());
    }
}
