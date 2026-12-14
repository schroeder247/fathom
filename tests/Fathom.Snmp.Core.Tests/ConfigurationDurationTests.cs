// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A duration means the same thing wherever it is written.</b> The shell and the command line read
/// <c>5</c> as five seconds and take <c>500ms</c>, <c>30s</c>, <c>5m</c>; a configuration file went through the
/// framework's binder, which reads <c>Timeout: 5</c> as five <em>days</em> and refuses <c>30s</c> outright. So the
/// one face meant to be written once and left alone was the one where a timeout typed the way every SNMP tool
/// takes it made a target hang for most of a week, with nothing said.
/// </summary>
/// <remarks>
/// Every key of the graph whose type is a duration takes one as an operator writes it
/// (<see cref="FathomDuration"/>), from any provider -- a file, an environment variable, a dictionary. A number
/// with no unit is refused where it is bound, naming the key and what to write: read as days it is never what was
/// meant, and read as seconds a file and the framework's own documentation would disagree in silence.
/// </remarks>
public sealed class ConfigurationDurationTests
{
    private static IConfiguration Configuration(params (string Key, string Value)[] words)
        => new ConfigurationBuilder().AddInMemoryCollection(
            words.Select(word => KeyValuePair.Create(word.Key, (string?)word.Value))
                .Append(KeyValuePair.Create("Environments:lab:Targets:0:Address", (string?)"127.0.0.1:1161"))).Build();

    [Theory]
    [InlineData("500ms", 0.5)]
    [InlineData("2s", 2)]
    [InlineData("5m", 300)]
    [InlineData("1h", 3600)]
    [InlineData("1d", 86_400)]
    [InlineData("00:00:02", 2)]
    public void A_duration_is_written_with_its_unit_or_as_a_time_span(string written, double seconds)
    {
        FathomConfiguration bound = FathomConfiguration.Bind(Configuration(("Environments:lab:Timeout", written)));

        Assert.Equal(TimeSpan.FromSeconds(seconds), bound.Environments["lab"].Timeout);
    }

    [Fact]
    public void Every_duration_key_takes_one_however_deep_it_sits()
    {
        FathomConfiguration bound = FathomConfiguration.Bind(Configuration(
            ("Environments:lab:Interval", "30s"),
            ("Environments:lab:Scopes:dc-a:Stagger", "250ms"),
            ("Environments:lab:Scopes:dc-a:Targets:0:Address", "127.0.0.1:1162"),
            ("Environments:lab:Scopes:dc-a:Targets:0:Channel:Timeout", "1500ms"),
            ("Watches:system:Interval", "1m"),
            ("Watches:system:Objects:0", "sysUpTime.0"),
            ("Identify:Every", "1h")));

        Assert.Equal(TimeSpan.FromSeconds(30), bound.Environments["lab"].Interval);
        Assert.Equal(TimeSpan.FromMilliseconds(250), bound.Environments["lab"].Scopes["dc-a"].Stagger);
        Assert.Equal(TimeSpan.FromMilliseconds(1500), bound.Environments["lab"].Scopes["dc-a"].Targets[0].Channel!.Timeout);
        Assert.Equal(TimeSpan.FromMinutes(1), bound.Watches["system"].Interval);
        Assert.Equal(TimeSpan.FromHours(1), bound.Identify!.Every);
    }

    [Theory]
    [InlineData("5")]
    [InlineData("30")]
    [InlineData("1.5")]
    public void A_number_with_no_unit_is_refused_naming_the_key_and_what_to_write(string written)
    {
        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(
            () => FathomConfiguration.Bind(Configuration(("Environments:lab:Timeout", written))));

        Assert.Contains("Environments:lab:Timeout", refused.Message, StringComparison.Ordinal);
        Assert.Contains($"{written}s", refused.Message, StringComparison.Ordinal);             // the fix, in the operator's own number
    }

    /// <summary>Zero is zero in every unit, so it needs none; and a count beside a duration is still a count.</summary>
    [Fact]
    public void Zero_needs_no_unit_and_a_count_is_not_a_duration()
    {
        FathomConfiguration bound = FathomConfiguration.Bind(Configuration(
            ("Environments:lab:Stagger", "0"),
            ("Environments:lab:Retries", "3")));

        Assert.Equal(TimeSpan.Zero, bound.Environments["lab"].Stagger);
        Assert.Equal(3, bound.Environments["lab"].Retries);
    }

    /// <summary>The host's own configuration is read the same way: <c>AddFathom</c> binds through the same view.</summary>
    [Fact]
    public async Task A_host_reads_a_duration_as_a_file_does()
    {
        var services = new ServiceCollection();
        services.AddFathom(Configuration(("Environments:lab:Timeout", "2s")));
        await using ServiceProvider provider = services.BuildServiceProvider();

        FathomConfiguration bound = provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<FathomConfiguration>>().Value;

        Assert.Equal(TimeSpan.FromSeconds(2), bound.Environments["lab"].Timeout);
    }
}
