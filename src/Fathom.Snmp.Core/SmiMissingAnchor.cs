// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
namespace Fathom;

/// <summary>
/// A parent that nothing defines, with the definitions of one module lost beneath it. The run-time import and the build both
/// say it from here, so they say it in the same words (beta DEV-010: the build said nothing, and the class was empty).
/// </summary>
/// <param name="Module">The module whose definitions are lost.</param>
/// <param name="Anchor">The name they hang under, which neither the files given nor the base corpus defines.</param>
/// <param name="Beneath">The definitions lost, in the order they were read.</param>
internal sealed record SmiMissingAnchor(string Module, string Anchor, IReadOnlyList<string> Beneath)
{
    /// <summary>The missing anchor, said against the definition it lost, or against itself when it lost several.</summary>
    public SmiDiagnostic Diagnostic => new(SmiSeverity.Warning, Module,
        Beneath.Count == 1
            ? $"unresolved OID: anchor '{Anchor}' is not defined in this import or the base corpus; import the module that defines it"
            : $"unresolved OID: anchor '{Anchor}' is not defined in this import or the base corpus, so the {Beneath.Count} definitions "
              + $"beneath it were skipped ({string.Join(", ", Beneath.Take(5))}{(Beneath.Count > 5 ? ", ..." : "")}); import the module that defines it",
        Beneath.Count == 1 ? Beneath[0] : Anchor);

    /// <summary>
    /// The causes of what never resolved, once per missing anchor (beta MIB-009): a module whose root is missing loses every
    /// node beneath it, and one line per descendant (201 for HP-SN-AGENT-MIB) buried the one cause. Each lost definition is
    /// followed up its own chain of lost anchors to the anchor nothing defines.
    /// </summary>
    /// <param name="unresolved">The definitions that got no OID.</param>
    public static IEnumerable<SmiMissingAnchor> Of(IEnumerable<SmiRawDefinition> unresolved)
    {
        var lost = new Dictionary<(string Module, string Name), SmiRawDefinition>();
        foreach (SmiRawDefinition d in unresolved) lost.TryAdd((d.Module, d.Name), d);

        return lost.Values.GroupBy(d =>
            {
                SmiRawDefinition root = d;
                var seen = new HashSet<(string, string)> { (d.Module, d.Name) };
                while (lost.TryGetValue((root.Module, root.Anchor), out SmiRawDefinition? up) && seen.Add((up.Module, up.Name))) root = up;
                return (root.Module, root.Anchor);
            })
            .Select(cause => new SmiMissingAnchor(cause.Key.Module, cause.Key.Anchor, [.. cause.Select(d => d.Name)]));
    }
}
