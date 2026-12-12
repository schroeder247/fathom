// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections;
using System.Collections.Specialized;
using System.Management.Automation;
using Microsoft.Extensions.Configuration;

namespace Fathom.PowerShell;

/// <summary>
/// <b>The sections Fathom's packages read, on the configuration object in the shell</b>: <c>$configuration.Store</c> and
/// <c>$configuration.AgentX</c>, the getters and setters of the members <c>Fathom.types.ps1xml</c> gives
/// <see cref="FathomConfiguration"/>. The object holds those sections (the shell does not load the packages, so it has no
/// options type for them), and these show each as the hashtable a file's section is, so <c>Format-List</c> shows the whole
/// configuration and a script reads <c>$configuration.Store.Retention</c>.
/// </summary>
/// <remarks>
/// A section is set whole — <c>$configuration.Store = @{ BatchSize = 500; Retention = '30d' }</c>, or
/// <c>$null</c> to take it away — because what is read is a copy of the section, not the section: it is read-only, so
/// <c>$configuration.Store.BatchSize = 500</c> is refused out loud rather than changing a copy nobody keeps. To edit in
/// place, take the hashtable (<c>Get-FathomConfiguration -AsHashtable</c>), change it, and make the object again
/// (<c>New-FathomConfiguration</c>): the object and the hashtable are one configuration.
/// </remarks>
public static class FathomConfigurationView
{
    /// <summary>The store's section, <c>Fathom:Store</c>, as a read-only hashtable; <see langword="null"/> when the configuration says nothing there.</summary>
    /// <param name="configuration">The configuration, as the shell holds it.</param>
    public static object? Store(PSObject configuration) => Part(configuration, nameof(Store));

    /// <summary>Write the store's section whole: a hashtable in its shape, or <see langword="null"/> to take it away.</summary>
    /// <param name="configuration">The configuration, as the shell holds it.</param>
    /// <param name="section">The section.</param>
    public static void SetStore(PSObject configuration, object? section) => Part(configuration, nameof(Store), section);

    /// <summary>The AgentX master and subagents, <c>Fathom:AgentX</c>, as a read-only hashtable; <see langword="null"/> when the configuration says nothing there.</summary>
    /// <param name="configuration">The configuration, as the shell holds it.</param>
    public static object? AgentX(PSObject configuration) => Part(configuration, nameof(AgentX));

    /// <summary>Write the AgentX section whole: a hashtable in its shape, or <see langword="null"/> to take it away.</summary>
    /// <param name="configuration">The configuration, as the shell holds it.</param>
    /// <param name="section">The section.</param>
    public static void SetAgentX(PSObject configuration, object? section) => Part(configuration, nameof(AgentX), section);

    private static object? Part(PSObject configuration, string name)
        => Of(configuration) is { } held && FathomConfiguration.ToDictionary(held).TryGetValue(name, out object? section)
            ? Frozen(FathomConfigurationFiles.Ordered(section))
            : null;

    private static void Part(PSObject configuration, string name, object? section)
    {
        FathomConfiguration held = Of(configuration) ?? throw new ArgumentException("not a configuration", nameof(configuration));
        IConfiguration keys = ConfigurationTransformationAttribute.Plain(section) switch
        {
            null => new ConfigurationBuilder().Build(),
            IDictionary hashtable => FathomConfiguration.ToConfiguration(hashtable),
            IConfiguration given => given,
            var other => throw new ArgumentException($"Fathom:{name} is written whole, as a hashtable in its shape (@{{ ... }}), or $null to take it away; not {other.GetType().Name}", nameof(section)),
        };
        held.WithSection(name, keys);
    }

    private static FathomConfiguration? Of(PSObject configuration) => configuration?.BaseObject as FathomConfiguration;

    // A copy that refuses a write, at every depth, so a change made to it is never one silently lost.
    private static object? Frozen(object? value) => value switch
    {
        OrderedDictionary map => Freeze(map),
        object[] items => Array.AsReadOnly(items.Select(Frozen).ToArray()),
        _ => value,
    };

    private static OrderedDictionary Freeze(OrderedDictionary map)
    {
        var copy = new OrderedDictionary(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry entry in map) copy[entry.Key] = Frozen(entry.Value);
        return copy.AsReadOnly();
    }
}
