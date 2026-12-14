// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Reflection;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>On net10 a lock field is a <see cref="System.Threading.Lock"/>, and every one of Fathom's is an
/// <see langword="object"/>.</b> The type exists precisely so the compiler can tell a monitor from an
/// arbitrary reference: <c>lock (someObject)</c> on a <see cref="System.Threading.Lock"/> value that has been
/// boxed or captured as <see langword="object"/> is a diagnostic, and the scoped
/// <see cref="System.Threading.Lock.EnterScope"/> cannot be forgotten the way a bare monitor can.
/// <para>
/// <c>docs/PHILOSOPHY-APPLIED.md:1142</c> records this gap as <b>four fields</b> and "a type change only",
/// naming <c>UsmEngine._refreshGate</c>, <c>KeyringUsmUserStore._gate</c>, <c>FathomSecrets.Gate</c> and
/// <c>UsmUserStores._gate</c>. There are <b>thirteen</b>, holding thirty <c>lock</c> statements, across
/// <c>Fathom.Snmp.Core</c> (nine), <c>Fathom.Snmp.Wire</c> (three) and <c>Fathom.Snmp.Ldap</c> (one). The four it names are
/// Wire's three plus <c>UsmEngine</c> — the table was written from one corner of the SDK.
/// </para>
/// <para>
/// That undercount and <c>DesignConformanceTests</c>' single-assembly view are <b>the same defect</b>: an
/// audit that looked at a subset of the shipped assemblies and stated its finding as though it had looked at
/// all of them. Which is why this fixture enumerates the assemblies rather than naming one.
/// </para>
/// <para>Defect ids J10 and H33 (September 2026 review).</para>
/// </summary>
public sealed class LockDisciplineTests
{
    /// <summary>
    /// Every Fathom library beside these test binaries. Discovered from the output directory rather than
    /// listed, so an assembly added to the SDK is covered the day it ships instead of the day someone
    /// remembers to extend a list — which is the omission this fixture exists to answer.
    /// </summary>
    private static IEnumerable<Assembly> Libraries()
    {
        foreach (string path in Directory.EnumerateFiles(AppContext.BaseDirectory, "Fathom.*.dll"))
        {
            string name = Path.GetFileNameWithoutExtension(path);
            if (name.EndsWith(".Tests", StringComparison.Ordinal) || name.EndsWith(".Generator", StringComparison.Ordinal))
                continue;

            Assembly? assembly = null;
            try { assembly = Assembly.LoadFrom(path); }
            catch (BadImageFormatException) { }
            catch (FileLoadException) { }
            if (assembly is not null) yield return assembly;
        }
    }

    private const BindingFlags Fields =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    /// <summary>
    /// A field that exists to be locked. Named by convention across the SDK — <c>_gate</c>, <c>_commit</c>,
    /// <c>_observing</c>, <c>_status</c>, <c>_reconcile</c>, <c>_refreshGate</c>, <c>_reading</c>,
    /// <c>Gate</c> — and always <see langword="readonly"/>; the type is what this rule is about, so the
    /// type cannot also be the way they are found.
    /// </summary>
    private static bool LooksLikeAMonitor(FieldInfo field) =>
        field.IsInitOnly
        && field.FieldType == typeof(object)
        && (field.Name.Contains("ate", StringComparison.Ordinal)          // _gate, Gate, _refreshGate
            || field.Name.Contains("ommit", StringComparison.Ordinal)
            || field.Name.Contains("bserv", StringComparison.Ordinal)
            || field.Name.Contains("tatus", StringComparison.Ordinal)
            || field.Name.Contains("econcil", StringComparison.Ordinal)
            || field.Name.Contains("eading", StringComparison.Ordinal));

    /// <summary>
    /// <b>J10.</b> No lock field is declared as <see langword="object"/>. Stated over every shipped assembly
    /// the test host can see, which is the change section J names as the gate on the rest of its rules.
    /// </summary>
    [Fact]
    public void No_lock_is_held_on_a_bare_object()
    {
        Assembly[] libraries = [.. Libraries()];
        Assert.NotEmpty(libraries);         // the enumeration found the SDK, so an empty result below is real

        string[] offenders =
        [
            .. from assembly in libraries
               from type in assembly.GetTypes()
               from field in type.GetFields(Fields)
               where LooksLikeAMonitor(field)
               orderby field.DeclaringType!.FullName, field.Name
               select $"{assembly.GetName().Name}: {type.Name}.{field.Name}"
        ];

        Assert.Empty(offenders);
    }

    /// <summary>
    /// <b>The control, and the gating item made visible.</b> The enumeration reaches past <c>Fathom.Snmp.Core</c>.
    /// `DesignConformanceTests` reflects over <c>typeof(FathomScope).Assembly</c> alone, so every rule it states
    /// is silent about the rest of the SDK; this asserts the shape that fixes that, and fails loudly if a
    /// future change narrows the view back to one assembly.
    /// </summary>
    [Fact]
    public void The_conformance_view_spans_more_than_one_shipped_assembly()
    {
        string[] names = [.. Libraries().Select(a => a.GetName().Name!).Order(StringComparer.Ordinal)];

        Assert.Contains("Fathom.Snmp.Core", names);
        Assert.Contains("Fathom.Snmp.Wire", names);
        Assert.True(names.Length >= 3, "the conformance view sees only: " + string.Join(", ", names));
    }
}
