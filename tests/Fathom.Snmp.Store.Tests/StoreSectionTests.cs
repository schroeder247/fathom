// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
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

    /// <summary>Without the store, its section is no part's: refused as the typo it may be, naming it.</summary>
    [Fact]
    public void Without_the_store_its_section_is_refused()
        => Assert.Contains("'Store'", Assert.Throws<InvalidOperationException>(() => FathomContext.From(File(("BatchSize", "250")))).Message, StringComparison.Ordinal);
}
