// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace Fathom.Store.Tests;

/// <summary>
/// <b>The store's words are its section of the one configuration</b> (CONVENTIONS §2b): <c>Fathom:Store</c>, claimed by
/// <c>AddFathomStore</c>, said in the same file as the estate — and code, where it speaks, speaks over the file, as an
/// options delegate does. A wrong word or value is refused naming its key, as the core's are.
/// </summary>
public sealed class StoreSectionTests
{
    private static IConfigurationRoot File(params (string Key, string Value)[] store)
        => new ConfigurationBuilder().AddInMemoryCollection(
            store.Select(word => KeyValuePair.Create($"Fathom:Store:{word.Key}", (string?)word.Value))
                .Append(KeyValuePair.Create("Fathom:Environments:lab:Targets:0:Name", (string?)"core-1"))
                .Append(KeyValuePair.Create("Fathom:Environments:lab:Targets:0:Address", (string?)"127.0.0.1:1161"))).Build();

    [Fact]
    public async Task The_stores_words_come_from_its_section_and_code_speaks_over_them()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        IConfigurationRoot file = File(("BatchSize", "250"), ("Retention", "30.00:00:00"));

        await using FathomContext fromFile = FathomContext.From(file, services => services.AddFathomStore(db => db.UseSqlite(connection)));
        FathomStoreOptions said = fromFile.Services.GetRequiredService<FathomSampleStore>().Options;
        Assert.Equal((250, TimeSpan.FromDays(30), TimeSpan.FromSeconds(10)), (said.BatchSize, said.Retention, said.FlushInterval));

        await using FathomContext overFile = FathomContext.From(file, services => services.AddFathomStore(db => db.UseSqlite(connection), store => store.BatchSize = 1));
        FathomStoreOptions spoken = overFile.Services.GetRequiredService<FathomSampleStore>().Options;
        Assert.Equal((1, TimeSpan.FromDays(30)), (spoken.BatchSize, spoken.Retention));
    }

    [Fact]
    public async Task A_wrong_store_word_or_value_is_refused_naming_its_key()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");

        await using FathomContext typo = FathomContext.From(File(("BatchSz", "250")), services => services.AddFathomStore(db => db.UseSqlite(connection)));
        Assert.Contains("'BatchSz'", Assert.Throws<InvalidOperationException>(() => typo.Services.GetRequiredService<FathomSampleStore>()).Message, StringComparison.Ordinal);

        await using FathomContext zero = FathomContext.From(File(("BatchSize", "0")), services => services.AddFathomStore(db => db.UseSqlite(connection)));
        Assert.Contains("Fathom:Store:BatchSize", Assert.Throws<OptionsValidationException>(() => zero.Services.GetRequiredService<FathomSampleStore>()).Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// Without the store, its section is still the store's: a context that has not added it (the command line's, the shell's)
    /// reads the file and leaves the section unchecked, so one file serves the service and the tools beside it.
    /// </summary>
    [Fact]
    public async Task Without_the_store_its_section_is_read_unchecked()
    {
        await using FathomContext without = FathomContext.From(File(("BatchSize", "250")));
        Assert.Equal("core-1", Assert.Single(without.Environments.Targets).Name);
    }

    /// <summary>The store's durations are written as the core's are: with their unit.</summary>
    [Fact]
    public async Task The_stores_durations_are_read_with_their_unit()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await using FathomContext context = FathomContext.From(File(("FlushInterval", "15s"), ("Retention", "90d")), services => services.AddFathomStore(db => db.UseSqlite(connection)));
        FathomStoreOptions said = context.Services.GetRequiredService<FathomSampleStore>().Options;
        Assert.Equal((TimeSpan.FromSeconds(15), TimeSpan.FromDays(90)), (said.FlushInterval, said.Retention));
    }
}
