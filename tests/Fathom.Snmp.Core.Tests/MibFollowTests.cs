// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Core.Tests.Compiled;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>The corpus follows its directories.</b> A module written into a directory the configuration names is
/// imported after the files settle, the corpus is a new value, and the tree composes itself over the new
/// names -- the same reconcile a configuration change takes.
/// </summary>
public sealed class MibFollowTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("fathom-mibs-").FullName;

    private const string AlphaMib = """
        ALPHA-MIB DEFINITIONS ::= BEGIN
        IMPORTS MODULE-IDENTITY, OBJECT-TYPE, enterprises FROM SNMPv2-SMI;
        alphaMIB MODULE-IDENTITY
            LAST-UPDATED "202601010000Z" ORGANIZATION "Alpha" CONTACT-INFO "noc@example.invalid" DESCRIPTION "Alpha."
            ::= { enterprises 9901 }
        alphaThing OBJECT-TYPE SYNTAX INTEGER MAX-ACCESS read-only STATUS current DESCRIPTION "A thing." ::= { alphaMIB 1 }
        END
        """;

    private const string BetaMib = """
        BETA-MIB DEFINITIONS ::= BEGIN
        IMPORTS MODULE-IDENTITY, OBJECT-TYPE, enterprises FROM SNMPv2-SMI;
        betaMIB MODULE-IDENTITY
            LAST-UPDATED "202601010000Z" ORGANIZATION "Beta" CONTACT-INFO "noc@example.invalid" DESCRIPTION "Beta."
            ::= { enterprises 9902 }
        betaThing OBJECT-TYPE SYNTAX INTEGER MAX-ACCESS read-only STATUS current DESCRIPTION "A thing." ::= { betaMIB 1 }
        END
        """;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static Task<bool> Until(Func<bool> condition) => Eventually.TrueAsync(condition);

    [Fact]
    public async Task A_module_written_into_a_named_directory_reaches_the_corpus_and_the_tree()
    {
        await File.WriteAllTextAsync(Path.Combine(_directory, "ALPHA-MIB.mib"), AlphaMib);
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Fathom:Mibs:Directories:0"] = _directory,
            ["Fathom:Mibs:Settle"] = "00:00:00.200",
            ["Fathom:Environments:lab:Targets:core-1:Address"] = "127.0.0.1:16999",
            ["Fathom:Environments:lab:Targets:core-1:Variables:0:Objects:0"] = "alphaThing",
        });
        builder.Services.AddFathom();
        using IHost host = builder.Build();
        SnmpMibSource source = host.Services.GetRequiredService<SnmpMibSource>();
        FathomEnvironments environment = host.Services.GetRequiredService<FathomEnvironments>();
        SnmpMib first = source.Current;

        Assert.True(first.TryResolve("alphaThing", out _));
        Assert.False(first.TryResolve("betaThing", out _));
        Assert.Same(first, environment.Mib);

        await File.WriteAllTextAsync(Path.Combine(_directory, "BETA-MIB.mib"), BetaMib);

        Assert.True(await Until(() => source.Generation == 1), "the corpus should be imported again once the files settle");
        Assert.True(source.Current.TryResolve("betaThing", out _));
        Assert.True(source.Current.TryResolve("alphaThing", out _));
        Assert.NotSame(first, source.Current);
        Assert.True(await Until(() => ReferenceEquals(environment.Mib, source.Current)), "the tree should compose over the new corpus");
        Assert.Same(source.Current, host.Services.GetRequiredService<SnmpMib>());       // a fresh ask gets the new value
    }

    /// <summary>
    /// An injected client lives as long as the container, and names with what the container's MIB is now, not with what it
    /// was when the client was made (design review DI-02).
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_injected_client_names_with_a_module_written_after_it(bool tree)
    {
        await using ISnmpListener device = SnmpVariableSet.From([new Varbind(Oid.Parse("1.3.6.1.4.1.9902.1.0"), SnmpValue.Integer(7))], SnmpMib.Default).Serve();
        await File.WriteAllTextAsync(Path.Combine(_directory, "ALPHA-MIB.mib"), AlphaMib);
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Fathom:Mibs:Directories:0"] = _directory,
            ["Fathom:Mibs:Settle"] = "00:00:00.200",
            ["Fathom:Environments:lab:Targets:fan-1:Address"] = device.EndPoint.ToString(),
        }).Build();
        var services = new ServiceCollection();
        if (tree) services.AddFathom(configuration);
        else services.AddSnmp(configuration);
        services.AddSnmpClient<AcmeFanMib.Client>();
        await using ServiceProvider provider = services.BuildServiceProvider();
        AcmeFanMib.Client fan = provider.GetRequiredKeyedService<AcmeFanMib.Client>("fan-1");
        Assert.NotEqual("betaThing.0", await NameAsync());

        await File.WriteAllTextAsync(Path.Combine(_directory, "BETA-MIB.mib"), BetaMib);

        SnmpMibSource source = provider.GetRequiredService<SnmpMibSource>();
        Assert.True(await Until(() => source.Generation == 1), "the corpus should be imported again once the files settle");
        Assert.Equal("betaThing.0", await NameAsync());

        async Task<string> NameAsync()
            => (await fan.GetAsync([new SnmpObjectReference(Oid.Parse("1.3.6.1.4.1.9902.1.0"))], TestContext.Current.CancellationToken).SingleAsync(TestContext.Current.CancellationToken)).Object.Name;
    }

    [Fact]
    public void A_corpus_that_is_not_followed_stays_as_it_was_folded()
    {
        var options = new FathomConfiguration().WithMibs(mibs => { mibs.Directories.Add(_directory); mibs.Follow = false; });
        using var context = FathomContext.From(options);
        SnmpMibSource source = context.Services.GetRequiredService<SnmpMibSource>();
        _ = source.Current;
        Assert.Equal(0, source.Generation);
    }
}
