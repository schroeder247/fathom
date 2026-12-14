// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
namespace Fathom;

/// <summary>
/// <b>Declare the class that holds your MIB tree.</b> Put it on a <c>partial</c> class, list your
/// <c>.mib</c> files as <c>AdditionalFiles</c> items, and the build fills it with a typed
/// <c>Oid&lt;T&gt;</c> for every object those modules define.
/// </summary>
/// <remarks>
/// <para>
/// <c>[MibTree] public static partial class Mib;</c>
/// </para>
/// <para>
/// <b>One tree, not one per module.</b> A module is where a definition was written down; it is not part of
/// what the object <i>is</i>. <c>ifInOctets</c> sits at 1.3.6.1.2.1.2.2.1.10 whether you compiled IF-MIB or
/// RFC1213-MIB, and RFC 2578 §3.5 registers every module into one shared tree. So every module you compile
/// fills one class, and you never name a module to reach an object. Name specific modules only to take a
/// subset.
/// </para>
/// <para>
/// <b>Why you declare it and the generator fills it.</b> The general philosophy's rule for source
/// generators is that the author declares the hook and the generator fills it, and names
/// <i>"generated new members the author did not declare"</i> as the anti-pattern. Before this, the MIB
/// generator invented a type out of nowhere: you could not name it, place it in your own namespace, choose
/// its accessibility, or see in your own source that it existed. Now the one line above is yours and
/// everything under it is derived.
/// </para>
/// <para>
/// <b>What is compiled and what is looked up.</b> RFC 2578 §7.1 fixes an object's <i>type</i> in the module
/// text, so the type is settled at build time and the compiler checks it. RFC 2578 §3.5 assigns its
/// <i>position</i> in a registration tree that another module may extend, so the position is resolved once
/// from the corpus on first use. That split is what lets a vendor module compile on its own: the build
/// never has to be handed the five modules it imports, which is the difference between a feature people can
/// use and one they give up on.
/// </para>
/// </remarks>
/// <param name="modules">
/// The modules to take, by the name their <c>DEFINITIONS ::= BEGIN</c> header spells. Empty — the usual
/// case — takes every module the compiler was given.
/// </param>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class MibTreeAttribute(params string[] modules) : Attribute
{
    /// <summary>The modules that fill the declaring class; empty means all of them.</summary>
    public IReadOnlyList<string> Modules { get; } = modules;
}
