// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>One configuration, every part of Fathom</b> (CONVENTIONS §2b) — the way .NET configures a library it hosts. A part
/// beyond the core (the store, a directory, the server) claims its section of <c>Fathom</c> where it is added, with
/// <c>AddFathomSection</c>, and binds its own options from it through the options pattern; the core binds the rest. So
/// one file says both, and strictness holds on both sides: a typo in the core's keys and a typo in the claimed section
/// are each refused naming the key, and a section that no part of the process claims is refused as the typo it may be.
/// </summary>
public sealed class SectionClaimTests
{
    private static IConfigurationRoot File(params (string Key, string Value)[] keys)
        => new ConfigurationBuilder().AddInMemoryCollection(
            keys.Select(key => KeyValuePair.Create(key.Key, (string?)key.Value))
                .Append(KeyValuePair.Create("Fathom:Environments:lab:Targets:0:Name", (string?)"core-1"))
                .Append(KeyValuePair.Create("Fathom:Environments:lab:Targets:0:Address", (string?)"127.0.0.1:1161"))).Build();

    private static IServiceCollection Archive(IServiceCollection services)
    {
        services.AddFathomSection<ArchiveOptions>((section, options) => section.Bind(options, binder => binder.ErrorOnUnknownConfiguration = true))
            .ValidateOnStart();
        return services;
    }

    [Fact]
    public async Task A_claimed_section_is_its_owners_and_the_core_binds_the_rest()
    {
        IConfigurationRoot file = File(("Fathom:Archive:Path", "/var/fathom"), ("Fathom:Archive:Keep", "30"));
        await using ServiceProvider provider = Archive(new ServiceCollection().AddFathom(file.GetSection("Fathom"))).BuildServiceProvider();

        Assert.Equal(("/var/fathom", 30), (provider.GetRequiredService<IOptions<ArchiveOptions>>().Value.Path, provider.GetRequiredService<IOptions<ArchiveOptions>>().Value.Keep));
        Assert.Equal("127.0.0.1:1161", provider.GetRequiredService<IOptions<FathomConfiguration>>().Value.Environments["lab"].Targets[0].Address);
    }

    [Fact]
    public async Task A_section_no_part_claims_is_refused_naming_it()
    {
        IConfigurationRoot file = File(("Fathom:Archive:Path", "/var/fathom"));
        await using ServiceProvider provider = new ServiceCollection().AddFathom(file.GetSection("Fathom")).BuildServiceProvider();

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<IOptions<FathomConfiguration>>().Value);
        Assert.Contains("'Archive'", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Strictness_holds_on_both_sides_of_a_claim()
    {
        IConfigurationRoot coreTypo = File(("Fathom:Archive:Path", "/var/fathom"), ("Fathom:Watchs:system:Objects:0", "sysName"));
        await using ServiceProvider core = Archive(new ServiceCollection().AddFathom(coreTypo.GetSection("Fathom"))).BuildServiceProvider();
        Assert.Contains("'Watchs'", Assert.Throws<InvalidOperationException>(() => core.GetRequiredService<IOptions<FathomConfiguration>>().Value).Message, StringComparison.Ordinal);

        IConfigurationRoot ownerTypo = File(("Fathom:Archive:Pth", "/var/fathom"));
        await using ServiceProvider owner = Archive(new ServiceCollection().AddFathom(ownerTypo.GetSection("Fathom"))).BuildServiceProvider();
        Assert.Contains("'Pth'", Assert.Throws<InvalidOperationException>(() => owner.GetRequiredService<IOptions<ArchiveOptions>>().Value).Message, StringComparison.Ordinal);
    }

    /// <summary>In a host the section is the host's own <c>Fathom</c>, layered as the host layers it, and followed as it reloads.</summary>
    [Fact]
    public async Task In_a_host_the_claimed_section_is_the_hosts_and_follows_it()
    {
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Configuration.AddConfiguration(File(("Fathom:Archive:Path", "/var/fathom"), ("Fathom:Archive:Keep", "30")));
        Archive(builder.Services.AddFathom());
        using IHost host = builder.Build();

        IOptionsMonitor<ArchiveOptions> archive = host.Services.GetRequiredService<IOptionsMonitor<ArchiveOptions>>();
        Assert.Equal(30, archive.CurrentValue.Keep);
        Assert.NotNull(host.Services.GetRequiredService<IOptions<FathomConfiguration>>().Value);

        builder.Configuration["Fathom:Archive:Keep"] = "60";
        ((IConfigurationRoot)builder.Configuration).Reload();                                  // announced, as a saved file is
        Assert.Equal(60, archive.CurrentValue.Keep);
        await Task.CompletedTask;
    }

    /// <summary>A context reads a file that holds a claimed section when its services add the part that claims it — and only then.</summary>
    [Fact]
    public async Task A_context_reads_a_claimed_section_when_its_services_claim_it()
    {
        IConfigurationRoot file = File(("Fathom:Archive:Path", "/var/fathom"), ("Fathom:Archive:Keep", "30"));

        await using FathomContext claimed = FathomContext.From(file, services => Archive(services));
        Assert.Equal(30, claimed.Services.GetRequiredService<IOptions<ArchiveOptions>>().Value.Keep);
        claimed.Set(new Dictionary<string, object?> { ["Watches:system:Objects:0"] = "sysName" });   // a write, validated with the claim in force

        Assert.Contains("'Archive'", Assert.Throws<InvalidOperationException>(() => FathomContext.From(file)).Message, StringComparison.Ordinal);
    }

    /// <summary>An options type says which section it is; the core's own sections are not anyone else's, and one name has one owner.</summary>
    [Fact]
    public void A_claim_names_its_own_section_and_only_its_own()
    {
        Assert.Contains("[FathomSection", Assert.Throws<InvalidOperationException>(() =>
            new ServiceCollection().AddFathomSection<Unmarked>((section, options) => section.Bind(options))).Message, StringComparison.Ordinal);
        Assert.Contains("Fathom:Environments", Assert.Throws<InvalidOperationException>(() =>
            new ServiceCollection().AddFathomSection<Environmental>((section, options) => section.Bind(options))).Message, StringComparison.Ordinal);

        IServiceCollection services = Archive(new ServiceCollection());
        Archive(services);                                                                         // the same owner again: one claim
        Assert.Single(services, descriptor => descriptor.ServiceType.Name == "FathomClaimedSection");
        Assert.Contains("one section has one owner", Assert.Throws<InvalidOperationException>(() =>
            services.AddFathomSection<AnotherArchive>((section, options) => section.Bind(options))).Message, StringComparison.Ordinal);
    }
}

// The options of parts the tests stand in for: one marked with its section, one marked with none, one with the core's,
// and a second owner for a name already claimed.
[FathomSection("Archive")]
public sealed class ArchiveOptions
{
    public string Path { get; set; } = string.Empty;

    public int Keep { get; set; }
}

public sealed class Unmarked
{
    public int Size { get; set; }
}

[FathomSection("environments")]
public sealed class Environmental
{
    public int Size { get; set; }
}

[FathomSection("archive")]
public sealed class AnotherArchive
{
    public int Size { get; set; }
}
