// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Reflection;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>The SDK names its secret-bearing models; it does not scan for them.</b> A scan of an assembly finds only
/// what a trimmer kept, so in a trimmed or native AOT binary a key could drop out of the set and its value be
/// shown in clear. Each assembly registers its marked models by type instead
/// (<see cref="FathomSecrets.Register{T}"/>), which is what keeps them. These hold the named lists to what a
/// scan finds here, where nothing is trimmed, so a mark on a new model cannot be left out.
/// </summary>
public sealed class SecretRegistrationTests
{
    private static IEnumerable<string> Scanned(Assembly assembly, SecretPosition position)
        => assembly.GetTypes()
            .SelectMany(type => type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            .Where(property => property.GetCustomAttribute<SecretAttribute>(inherit: true) is { } mark && mark.Position == position)
            .Select(property => char.ToLowerInvariant(property.Name[0]) + property.Name[1..]);

    public static TheoryData<string> Assemblies => [.. new[] { typeof(FathomSecrets), typeof(SnmpEngine), typeof(FathomConfiguration) }.Select(type => type.Assembly.GetName().Name!)];

    private static Assembly Named(string name) => AppDomain.CurrentDomain.GetAssemblies().Single(assembly => assembly.GetName().Name == name);

    [Theory]
    [MemberData(nameof(Assemblies))]
    public void Every_marked_value_of_an_sdk_assembly_is_a_registered_key(string assembly)
    {
        _ = new FathomConfiguration();                                                // the graph's type registers its marks

        string[] scanned = [.. Scanned(Named(assembly), SecretPosition.Value).Distinct()];

        Assert.NotEmpty(scanned);
        Assert.All(scanned, key => Assert.True(FathomSecrets.IsSecret(key), $"{key} is marked in {assembly} and no named model registers it"));
    }

    [Theory]
    [MemberData(nameof(Assemblies))]
    public void Every_marked_map_of_an_sdk_assembly_is_a_registered_keyed_secret(string assembly)
    {
        _ = new FathomConfiguration();

        Assert.All(Scanned(Named(assembly), SecretPosition.Key).Distinct(), key => Assert.True(FathomSecrets.IsKeyedSecret(key), $"{key} is a marked map in {assembly} and no named model registers it"));
    }

    private sealed class Mine
    {
        [Secret]
        public string? LicenceKey { get; set; }

        public string? Plain { get; set; }
    }

    [Fact]
    public void A_consumers_model_is_registered_by_naming_it()
    {
        FathomSecrets.Register<Mine>();

        Assert.True(FathomSecrets.IsSecret("licenceKey"));
        Assert.True(FathomSecrets.IsSecret("LicenceKey"));
        Assert.False(FathomSecrets.IsSecret("plain"));
    }
}
