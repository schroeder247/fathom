// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
namespace Fathom;

/// <summary>The outcome of importing MIB text: the resolved nodes plus any <see cref="SmiDiagnostic"/>s raised — and, read the other way, the <see cref="Modules"/> they came from.</summary>
/// <param name="Nodes">The successfully resolved MIB nodes.</param>
/// <param name="Diagnostics">Every parse/resolve problem found, most useful sorted by module.</param>
public sealed record MibImportResult(IReadOnlyList<MibNode> Nodes, IReadOnlyList<SmiDiagnostic> Diagnostics) : IReadOnlyList<MibNode>
{
    private readonly IReadOnlyDictionary<string, IReadOnlyList<string>>? _imports;

    internal MibImportResult(IReadOnlyList<MibNode> nodes, IReadOnlyList<SmiDiagnostic> diagnostics, IReadOnlyDictionary<string, IReadOnlyList<string>> imports)
        : this(nodes, diagnostics) => _imports = imports;

    /// <summary>
    /// The import read as its information modules (RFC 2578 §3), keyed by module name — each with its nodes,
    /// its MODULE-IDENTITY and what it imports, exactly as <see cref="SnmpMib.Modules"/> reports them
    /// once added. Computed from <see cref="Nodes"/> on each read.
    /// </summary>
    public IReadOnlyDictionary<string, MibModule> Modules => Nodes
        .GroupBy(node => node.Module, StringComparer.Ordinal)
        .ToDictionary(group => group.Key, group => new MibModule(group.Key, group), StringComparer.Ordinal);

    // ---- IReadOnlyList<MibNode>: an import result reads as its nodes (the diagnostics ride along) ----
    /// <summary>The node at <paramref name="index"/>.</summary>
    public MibNode this[int index] => Nodes[index];
    /// <summary>The number of resolved nodes.</summary>
    public int Count => Nodes.Count;
    /// <summary>Enumerate the resolved nodes.</summary>
    public IEnumerator<MibNode> GetEnumerator() => Nodes.GetEnumerator();
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>True if any diagnostic is an <see cref="SmiSeverity.Error"/> (a whole module was lost).</summary>
    public bool HasErrors => Diagnostics.Any(d => d.Severity == SmiSeverity.Error);

    /// <summary>The number of <see cref="SmiSeverity.Error"/> diagnostics (modules lost).</summary>
    public int ErrorCount => Diagnostics.Count(d => d.Severity == SmiSeverity.Error);

    /// <summary>The number of <see cref="SmiSeverity.Warning"/> diagnostics (definitions/references dropped).</summary>
    public int WarningCount => Diagnostics.Count(d => d.Severity == SmiSeverity.Warning);

    /// <summary>
    /// Throw an <see cref="SmiImportException"/> if any diagnostic reached <paramref name="minimum"/> severity —
    /// the "strict import" gate. Defaults to throwing only on <see cref="SmiSeverity.Error"/> (a lost module);
    /// pass <see cref="SmiSeverity.Warning"/> to also fail on any dropped definition or unresolved reference.
    /// </summary>
    /// <returns>This result, so it can be chained: <c>var mib = result.ThrowOnProblems().Nodes;</c>.</returns>
    public MibImportResult ThrowOnProblems(SmiSeverity minimum = SmiSeverity.Error)
    {
        if (Diagnostics.Any(d => d.Severity >= minimum))
            throw new SmiImportException(Diagnostics.Where(d => d.Severity >= minimum).ToList());
        return this;
    }

    /// <summary>
    /// A human-readable, grouped report of every problem — errors first, then warnings, grouped by module —
    /// suitable for a log line, a CLI, or an exception message. Empty string when the import was clean.
    /// </summary>
    public string Report()
    {
        if (Diagnostics.Count == 0) return string.Empty;
        var sb = new System.Text.StringBuilder();
        sb.Append(ErrorCount).Append(" error(s), ").Append(WarningCount).Append(" warning(s) across ")
          .Append(Diagnostics.Select(d => d.Module).Distinct().Count()).AppendLine(" module(s):");
        foreach (IGrouping<string, SmiDiagnostic> module in Diagnostics
                     .OrderByDescending(d => d.Severity)
                     .GroupBy(d => d.Module)
                     .OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            sb.Append("  ").AppendLine(module.Key);
            foreach (SmiDiagnostic d in module.OrderByDescending(x => x.Severity))
                sb.Append("    ").Append(d.Severity == SmiSeverity.Error ? "error" : "warning").Append(": ")
                  .Append(d.Symbol is null ? "" : d.Symbol + ": ").AppendLine(d.Message);
        }
        return sb.ToString();
    }
}

/// <summary>
/// Thrown by <see cref="MibImportResult.ThrowOnProblems"/> when a strict import hits problems — the "MIB won't
/// compile" error. It carries every <see cref="SmiDiagnostic"/> that tripped the gate, and its message is the
/// grouped, human-readable report so an uncaught throw already prints what went wrong.
/// </summary>
public sealed class SmiImportException : Exception
{
    /// <summary>Create the exception from the diagnostics that tripped the strict gate.</summary>
    /// <param name="diagnostics">The problems that caused the failure (errors and/or warnings).</param>
    public SmiImportException(IReadOnlyList<SmiDiagnostic> diagnostics)
        : base(Format(diagnostics))
        => Diagnostics = diagnostics;

    // The three constructors the BCL expects (CA1032). Diagnostics stays non-null on every path, so a
    // handler can always enumerate it without a null check.
    /// <summary>Initializes the exception.</summary>
    public SmiImportException() => Diagnostics = Array.Empty<SmiDiagnostic>();

    /// <summary>Initializes the exception with a message.</summary>
    /// <param name="message">The message.</param>
    public SmiImportException(string message) : base(message) => Diagnostics = Array.Empty<SmiDiagnostic>();

    /// <summary>Initializes the exception with a message and the error that caused it.</summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The underlying error.</param>
    public SmiImportException(string message, Exception innerException)
        : base(message, innerException) => Diagnostics = Array.Empty<SmiDiagnostic>();

    /// <summary>Every diagnostic that caused this failure.</summary>
    public IReadOnlyList<SmiDiagnostic> Diagnostics { get; }

    private static string Format(IReadOnlyList<SmiDiagnostic> diagnostics)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        int errors = diagnostics.Count(d => d.Severity == SmiSeverity.Error);
        var sb = new System.Text.StringBuilder();
        sb.Append("MIB import failed: ").Append(errors).Append(" error(s), ")
          .Append(diagnostics.Count - errors).AppendLine(" warning(s):");
        foreach (SmiDiagnostic d in diagnostics.OrderByDescending(x => x.Severity).Take(50))
            sb.Append("  ").AppendLine(d.ToString());
        if (diagnostics.Count > 50) sb.Append("  … and ").Append(diagnostics.Count - 50).AppendLine(" more");
        return sb.ToString();
    }
}
