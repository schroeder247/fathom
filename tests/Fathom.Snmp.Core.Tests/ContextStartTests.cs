// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A context that cannot start says why (M7).</b> The reason a configuration cannot run -- a module file that is
/// not there, a user nothing declares -- is the error the caller sees, never what stopping a host that never
/// started says about itself. And a glob in <c>Mibs:Directories</c>, which the configuration reference
/// configurations, imports what it matches.
/// </summary>
public sealed class ContextStartTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("fathom-start-").FullName;

    private const string AlphaMib = """
        ALPHA-MIB DEFINITIONS ::= BEGIN
        IMPORTS MODULE-IDENTITY, OBJECT-TYPE, enterprises FROM SNMPv2-SMI;
        alphaMIB MODULE-IDENTITY
            LAST-UPDATED "202601010000Z" ORGANIZATION "Alpha" CONTACT-INFO "noc@example.invalid" DESCRIPTION "Alpha."
            ::= { enterprises 9901 }
        alphaThing OBJECT-TYPE SYNTAX INTEGER MAX-ACCESS read-only STATUS current DESCRIPTION "A thing." ::= { alphaMIB 1 }
        END
        """;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static async Task<Exception> StartFailure(FathomConfiguration configuration)
    {
        await using FathomContext context = FathomContext.From(configuration);                          // a context that never started disposes quietly
        return await Record.ExceptionAsync(() => context.StartAsync()) ?? throw new Xunit.Sdk.XunitException("the context started");
    }

    [Fact]
    public void A_module_file_that_is_not_there_is_refused_naming_the_key()
    {
        string missing = Path.Combine(_directory, "nope.mib");

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(
            () => FathomContext.From(new FathomConfiguration().WithMibs(mibs => mibs.Modules.Add(missing))));

        Assert.Contains("Fathom:Mibs:Modules:0", refused.Message, StringComparison.Ordinal);
        Assert.Contains("nope.mib", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_directory_word_whose_root_is_not_there_is_refused_naming_the_key()
    {
        string missing = Path.Combine(_directory, "absent", "**", "*.mib");

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(
            () => FathomContext.From(new FathomConfiguration().WithMibs(mibs => mibs.Directories.Add(missing))));

        Assert.Contains("Fathom:Mibs:Directories:0", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_user_nothing_declares_is_the_error_a_start_reports()
    {
        FathomConfiguration configuration = new FathomConfiguration()
            .Environment("lab", lab => lab.WithUser("ghost").Target("core-1", "127.0.0.1"));

        Exception failure = await StartFailure(configuration);

        Assert.IsNotType<ArgumentNullException>(failure);
        Assert.Contains("ghost", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_stopped_context_that_never_started_stops_quietly()
    {
        await using FathomContext context = FathomContext.From(new FathomConfiguration());

        await context.StopAsync();                                                                 // nothing started, nothing to stop
    }

    [Theory]
    [InlineData("vendor/**")]
    [InlineData("**/*.mib")]
    [InlineData("vendor/*.mib")]
    public async Task A_glob_in_Mibs_Directories_imports_what_it_matches(string glob)
    {
        Directory.CreateDirectory(Path.Combine(_directory, "vendor"));
        await File.WriteAllTextAsync(Path.Combine(_directory, "vendor", "ALPHA-MIB.mib"), AlphaMib);
        string word = Path.Combine(_directory, glob);                                             // absolute: the root is plain, the tail a glob

        await using FathomContext context = FathomContext.From(new FathomConfiguration().WithMibs(mibs => { mibs.Directories.Add(word); mibs.Follow = false; }));
        await context.StartAsync();

        Assert.True(context.Mib.TryResolve("alphaThing", out _), $"'{word}' imported nothing");
    }
}
