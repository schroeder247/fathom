// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>The configuration object is the whole configuration</b>, the sections parts beyond the core read included. A file
/// read into it, a hashtable cast to it and a fluent chain that wrote it all leave by every exit — the dictionary, the
/// JSON, a context, a rebind — with <c>Store</c>, <c>AgentX</c> and any claimed section still in them, so composing
/// through the object never drops what the file said. The core holds a part's section as it was said; the part reads it
/// with <c>GetSection</c> and writes it with <c>WithSection</c>.
/// </summary>
public sealed class ConfigurationPartsTests
{
    private static IConfiguration File(params (string Key, string Value)[] keys)
        => new ConfigurationBuilder().AddInMemoryCollection(
            keys.Select(key => KeyValuePair.Create(key.Key, (string?)key.Value))
                .Append(KeyValuePair.Create("Environments:lab:Targets:0:Name", (string?)"core-1"))
                .Append(KeyValuePair.Create("Environments:lab:Targets:0:Address", (string?)"127.0.0.1:1161"))).Build();

    private static IConfiguration Keys(params (string Key, string Value)[] keys)
        => new ConfigurationBuilder().AddInMemoryCollection(keys.Select(key => KeyValuePair.Create(key.Key, (string?)key.Value))).Build();

    private static IServiceCollection Archive(IServiceCollection services)
    {
        services.AddFathomSection<ArchiveOptions>((section, options) => section.Bind(options, binder => binder.ErrorOnUnknownConfiguration = true));
        return services;
    }

    [Fact]
    public void A_file_bound_into_the_object_keeps_the_sections_its_packages_read()
    {
        FathomConfiguration configuration = FathomConfiguration.Bind(File(
            ("Store:BatchSize", "250"), ("Store:Retention", "30d"),
            ("AgentX:Master:Agent", "main"), ("AgentX:Master:Listen:0", "unix:/var/agentx/master"), ("AgentX:Master:SocketPermissions", "0660")));

        IReadOnlyDictionary<string, object?> said = FathomConfiguration.ToDictionary(configuration);
        var store = (IReadOnlyDictionary<string, object?>)said["Store"]!;
        Assert.Equal(250L, store["BatchSize"]);                                                     // a whole number as one,
        Assert.Equal("30d", store["Retention"]);                                                    // the rest as written
        var master = (IReadOnlyDictionary<string, object?>)((IReadOnlyDictionary<string, object?>)said["AgentX"]!)["Master"]!;
        Assert.Equal(["unix:/var/agentx/master"], (IEnumerable<object?>)master["Listen"]!);
        Assert.Equal("0660", master["SocketPermissions"]);                                          // not a number: it reads back as other text
        Assert.Contains("\"Store\"", FathomConfiguration.ToJson(configuration), StringComparison.Ordinal);

        // Rebound from its own dictionary, the object is the same object.
        FathomConfiguration again = FathomConfiguration.Bind((IDictionary)FathomConfiguration.ToDictionary(configuration));
        Assert.Equal(FathomConfiguration.ToJson(configuration), FathomConfiguration.ToJson(again));
    }

    [Fact]
    public async Task A_context_made_from_the_object_hands_each_part_its_section()
    {
        FathomConfiguration configuration = FathomConfiguration.Bind(File()).WithSection("Archive", Keys(("Path", "/var/fathom"), ("Keep", "30")));

        await using FathomContext context = FathomContext.From(configuration, services => Archive(services));
        Assert.Equal(("/var/fathom", 30), (context.Services.GetRequiredService<IOptions<ArchiveOptions>>().Value.Path, context.Services.GetRequiredService<IOptions<ArchiveOptions>>().Value.Keep));
        Assert.Equal("30", context.Options.GetSection("Archive")["Keep"]);                         // the context's own object carries it on
    }

    [Fact]
    public void A_parts_options_are_written_as_what_differs_from_their_defaults_and_read_back_typed()
    {
        var archive = new ArchiveOptions { Path = "/var/fathom", Every = TimeSpan.FromSeconds(15) };
        archive.Tiers["cold"] = new ArchiveTier { After = TimeSpan.FromDays(30) };
        archive.Tiers["warm"] = new ArchiveTier();
        FathomConfiguration configuration = new FathomConfiguration().WithSection(archive, ArchiveJson.Default.ArchiveOptions);

        var said = (IReadOnlyDictionary<string, object?>)FathomConfiguration.ToDictionary(configuration)["Archive"]!;
        Assert.Equal(["Every", "Path", "Tiers"], said.Keys.Order(StringComparer.Ordinal));          // Keep is its default, and says nothing
        Assert.Equal(["cold"], ((IReadOnlyDictionary<string, object?>)said["Tiers"]!).Keys);       // nor does a tier that sets nothing

        var read = new ArchiveOptions();
        configuration.GetSection("Archive", typeof(ArchiveOptions)).Bind(read, binder => binder.ErrorOnUnknownConfiguration = true);
        Assert.Equal(("/var/fathom", 0, TimeSpan.FromSeconds(15), TimeSpan.FromDays(30)), (read.Path, read.Keep, read.Every, read.Tiers["cold"].After));
    }

    [Fact]
    public void A_parts_section_reads_a_duration_with_its_unit_given_its_type()
    {
        FathomConfiguration configuration = new FathomConfiguration()
            .WithSection("Archive", Keys(("Every", "2m")));

        var read = new ArchiveOptions();
        configuration.GetSection("Archive", typeof(ArchiveOptions)).Bind(read);
        Assert.Equal(TimeSpan.FromMinutes(2), read.Every);
        Assert.Equal("2m", configuration.GetSection("Archive")["Every"]);                          // raw, as it was said
        Assert.False(configuration.GetSection("Store").Exists());                                  // a section it does not hold is empty
    }

    [Fact]
    public void Writing_nothing_takes_a_section_away()
    {
        FathomConfiguration configuration = FathomConfiguration.Bind(File(("Store:BatchSize", "250")));
        configuration.WithSection("Store", Keys());
        Assert.False(FathomConfiguration.ToDictionary(configuration).ContainsKey("Store"));
    }

    [Fact]
    public void A_parts_section_is_never_one_of_the_cores()
    {
        IConfiguration keys = Keys(("Objects:0", "sysName"));
        Assert.Contains("Fathom:Watches is the core's own section", Assert.Throws<ArgumentException>(() => new FathomConfiguration().WithSection("watches", keys)).Message, StringComparison.Ordinal);
        Assert.Contains("is a path", Assert.Throws<ArgumentException>(() => new FathomConfiguration().WithSection("Store:BatchSize", keys)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_secret_in_a_parts_section_leaves_for_a_reader_withheld()
    {
        FathomConfiguration configuration = new FathomConfiguration()
            .WithSection("Archive", Keys(("Path", "/var/fathom"), ("Mirror:Community", "s3cret")));

        var withheld = (IReadOnlyDictionary<string, object?>)FathomConfiguration.ToRedactedDictionary(configuration)["Archive"]!;
        Assert.Equal("***", ((IReadOnlyDictionary<string, object?>)withheld["Mirror"]!)["Community"]);
        Assert.Equal("/var/fathom", withheld["Path"]);
        Assert.DoesNotContain("s3cret", FathomConfiguration.ToRedactedJson(configuration), StringComparison.Ordinal);
        Assert.Contains("s3cret", FathomConfiguration.ToJson(configuration), StringComparison.Ordinal);   // the composition currency keeps it
    }

    [Fact]
    public async Task A_host_composed_from_a_file_and_a_chain_holds_both_sides_parts()
    {
        IConfiguration file = File(("Store:BatchSize", "250"));
        await using ServiceProvider provider = new ServiceCollection()
            .AddFathom(file)
            .AddFathom(snmp => snmp.WithSection("AgentX", Keys(("Master:Agent", "main"))))
            .BuildServiceProvider();

        FathomConfiguration bound = provider.GetRequiredService<IOptions<FathomConfiguration>>().Value;
        Assert.Equal(("250", "main"), (bound.GetSection("Store")["BatchSize"], bound.GetSection("AgentX")["Master:Agent"]));
    }
}

[JsonSourceGenerationOptions(DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(ArchiveOptions))]
internal sealed partial class ArchiveJson : JsonSerializerContext;
