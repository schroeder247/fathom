// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
namespace Fathom;

/// <summary>How many of a section there are — which decides the shape of its property on the graph.</summary>
public enum FathomOptionsCardinality
{
    /// <summary>One, or none: <c>security:</c>, <c>store:</c>. Binds as <c>T?</c>.</summary>
    One,

    /// <summary>An ordered list: <c>targets:</c>, <c>policies:</c>. Binds as <c>List&lt;T&gt;?</c>.</summary>
    Many,

    /// <summary>Keyed by name, the name being data: <c>agents:</c>. Binds as <c>Dictionary&lt;string, T&gt;?</c>.</summary>
    Named,
}

/// <summary>
/// <b>The shared shape.</b> An options type carrying this attribute <em>is</em> a section of Fathom's one
/// configuration graph — that is the whole declaration, and it is the only one. From it the generator emits
/// the property on <c>FathomConfiguration</c> (so the key exists), and the member of
/// <c>FathomConfigurationSection</c> the composition root must switch over (so the section is composed).
/// Neither can be forgotten, because neither is written by hand.
/// <para>
/// <b>Root sections only.</b> A nested options type — a channel profile inside <c>channels: named:</c>, a
/// USM user inside <c>security: users:</c> — needs no attribute: its key is its property path, and the path
/// is already stated by the property. Only a section with nowhere else to be named declares its key here.
/// </para>
/// <para>
/// Not the BCL's <c>ConfigurationKeyNameAttribute</c>, which <em>renames</em> one property for the binder.
/// This one says a type is a section, which is a fact about the composition surface rather than about a
/// property's spelling. See <c>docs/CONVENTIONS.md</c> §2a.
/// </para>
/// </summary>
/// <param name="key">The section's key inside the <c>snmp</c> section — <c>targets</c>, <c>security</c>.</param>
/// <param name="cardinality">Whether the section is one value, a list, or a dictionary keyed by name.</param>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class OptionsSectionAttribute(string key, FathomOptionsCardinality cardinality = FathomOptionsCardinality.One)
    : Attribute
{
    /// <summary>The section's key inside the <c>snmp</c> section.</summary>
    public string Key { get; } = key ?? throw new ArgumentNullException(nameof(key));

    /// <summary>Whether the section is one value, an ordered list, or a dictionary keyed by name.</summary>
    public FathomOptionsCardinality Cardinality { get; } = cardinality;

    /// <summary>
    /// Where the section falls in composition order — the one thing about a section that the schema cannot
    /// derive, because it is domain knowledge (security before the targets that reference its users; MIB
    /// directories before the modules looked up under them). Stated once, on the section, and read by the
    /// generator to order <c>FathomConfigurationSections.InOrder</c>.
    /// </summary>
    public int Order { get; set; }
}

/// <summary>
/// <b>Options a section keeps by name</b>: an environment, a scope, a watch, a policy, a sink, a channel profile, a
/// receiver, an agent -- the rows <c>Add(name)</c>
/// adds and continues.
/// </summary>
/// <remarks>
/// A constraint, not a contract. <c>Add(name)</c> is an extension on <see cref="IDictionary{TKey, TValue}"/>, so
/// without it every <c>IDictionary&lt;string, T&gt;</c> in a program that says <c>using Fathom;</c> gained a verb
/// that adds a new <c>T</c>; with it, only Fathom's own sections do.
/// </remarks>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1040:Avoid empty interfaces", Justification = "a generic constraint that keeps the section verbs off every other dictionary; it has nothing to declare")]
public interface IFathomNamedOptions;
