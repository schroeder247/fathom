// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Fathom.Configuration.Generator;

/// <summary>
/// <b>A composition verb must write the one options graph.</b> This is the compile-time replacement for the
/// parity test that used to reflect over the composition surface and compare it against a hand-kept list of
/// exemptions — and for the <c>[ConfigurationKey("targets")]</c> attribute that used to restate, as a string,
/// a fact the verb's own body already carried.
/// <para>
/// <b>Nothing is listed.</b> A composition verb is derived from its signature (a public static
/// <c>Add*</c>/<c>With*</c>/<c>Require*</c> extension on the service collection or an SDK builder), and so is
/// its exemption: a verb has nothing a file could say when <b>every</b> argument it takes is <em>code</em> —
/// a delegate (<c>AddSnmpChannelDecorator(Func&lt;ISnmpChannel, ISnmpChannel&gt;)</c>: a function has no file
/// spelling), a <c>System.Type</c>, or a type parameter (a class has no file spelling) — or when it takes no
/// arguments at all (<c>AddSnmpNotificationSender()</c>: a verb with nothing to say carries no setting). One
/// nameable argument beside a delegate (<c>AddSnmpAgent(string name, Func&lt;…&gt;)</c>) is still a setting
/// the file must be able to express, so that verb must write the graph.
/// </para>
/// <para>
/// "Writes the graph" is transitive within the compilation, which is what lets an overload forward to a
/// sibling and a builder verb funnel through a private <c>Declare</c> helper. It fails <b>open</b> across an
/// assembly boundary: a verb whose only write happens inside a helper in another assembly is not reported,
/// because an analyzer that false-positives gets suppressed, and a suppression list is the very thing this
/// rule exists to delete.
/// </para>
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class CompositionVerbAnalyzer : DiagnosticAnalyzer
{
    private const string Category = "Fathom.Configuration";

    /// <summary>FA1001 — a composition verb that neither writes the options graph nor takes only code.</summary>
    public static readonly DiagnosticDescriptor MustWriteTheGraph = new(
        id: "FA1001",
        title: "A composition verb must write the one options graph",
        messageFormat: "'{0}' composes something a file cannot say: it never writes FathomConfiguration, and it does not take only code. "
                       + "Write the section it configures into the graph, or let its signature say it registers only code by taking a delegate or a type parameter.",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "The fluent face and the file face are one graph. A verb that configures something without writing that graph "
                     + "is a setting a file cannot express, which is exactly the drift the shared shape exists to make impossible. "
                     + "See docs/CONVENTIONS.md section 2a.",
        helpLinkUri: "https://schroeder247.github.io/fathom/articles/reference/conventions.html",
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    /// <inheritdoc/>
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(MustWriteTheGraph);

    /// <inheritdoc/>
    public override void Initialize(AnalysisContext context)
    {
        if (context == null) throw new ArgumentNullException(nameof(context));
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.RegisterCompilationStartAction(Start);
    }

    private static void Start(CompilationStartAnalysisContext context)
    {
        INamedTypeSymbol? root = context.Compilation.GetTypeByMetadataName(FathomOptionsGraphGenerator.RootName);
        INamedTypeSymbol? services = context.Compilation.GetTypeByMetadataName("Microsoft.Extensions.DependencyInjection.IServiceCollection");
        if (root == null || services == null) return;

        // Three facts gathered per method body, then folded once at the end: who writes the graph directly,
        // who calls whom (so a forwarding overload inherits its target's write), and which methods are verbs.
        var writers = new ConcurrentDictionary<IMethodSymbol, bool>(Methods.Comparer);
        var calls = new ConcurrentDictionary<IMethodSymbol, ConcurrentDictionary<IMethodSymbol, bool>>(Methods.Comparer);
        var verbs = new ConcurrentDictionary<IMethodSymbol, bool>(Methods.Comparer);

        context.RegisterSymbolAction(symbolContext =>
        {
            if (symbolContext.Symbol is IMethodSymbol method && IsCompositionVerb(method, services) && !TakesOnlyCode(method))
                verbs[method.OriginalDefinition] = true;
        }, SymbolKind.Method);

        context.RegisterOperationAction(operationContext =>
        {
            if (operationContext.ContainingSymbol is not IMethodSymbol caller) return;
            if (operationContext.Operation is not IInvocationOperation invocation) return;
            IMethodSymbol callee = invocation.TargetMethod;

            // Configure<FathomConfiguration>(…) — and anything else generic over the root, which is the
            // one shape a write can take. Matching the TYPE ARGUMENT rather than the method name keeps this
            // true for a future sink that is not called Configure.
            if (callee.TypeArguments.Any(t => SymbolEqualityComparer.Default.Equals(t, root))
                || callee.ConstructedFrom.TypeArguments.Any(t => SymbolEqualityComparer.Default.Equals(t, root)))
            {
                writers[caller.OriginalDefinition] = true;
                return;
            }

            // An edge only matters when the callee's body is in THIS compilation — otherwise there is nothing
            // to propagate through, and the rule fails open by design.
            if (callee.OriginalDefinition.DeclaringSyntaxReferences.Length == 0) return;
            calls.GetOrAdd(caller.OriginalDefinition,
                    _ => new ConcurrentDictionary<IMethodSymbol, bool>(Methods.Comparer))
                [callee.OriginalDefinition] = true;
        }, OperationKind.Invocation);

        context.RegisterCompilationEndAction(endContext =>
        {
            // Callers-of, so a direct writer's write flows backwards to everything that reaches it.
            var callersOf = new Dictionary<IMethodSymbol, List<IMethodSymbol>>(Methods.Comparer);
            foreach (KeyValuePair<IMethodSymbol, ConcurrentDictionary<IMethodSymbol, bool>> edge in calls)
                foreach (IMethodSymbol callee in edge.Value.Keys)
                {
                    if (!callersOf.TryGetValue(callee, out List<IMethodSymbol>? list))
                        callersOf[callee] = list = new List<IMethodSymbol>();
                    list.Add(edge.Key);
                }

            var reaches = new HashSet<IMethodSymbol>(writers.Keys, Methods.Comparer);
            var queue = new Queue<IMethodSymbol>(writers.Keys);
            while (queue.Count > 0)
            {
                IMethodSymbol next = queue.Dequeue();
                if (!callersOf.TryGetValue(next, out List<IMethodSymbol>? callers)) continue;
                foreach (IMethodSymbol caller in callers)
                    if (reaches.Add(caller)) queue.Enqueue(caller);
            }

            foreach (IMethodSymbol verb in verbs.Keys)
            {
                if (reaches.Contains(verb)) continue;
                Location location = verb.Locations.FirstOrDefault(l => l.IsInSource) ?? Location.None;
                endContext.ReportDiagnostic(Diagnostic.Create(MustWriteTheGraph, location, Describe(verb)));
            }
        });
    }

    // The composition surface, derived: a public static Add*/With*/Require* extension whose receiver is the
    // service collection or one of the SDK's DI builders. Exactly the set an application composes with.
    private static bool IsCompositionVerb(IMethodSymbol method, INamedTypeSymbol services)
    {
        if (!method.IsStatic || !method.IsExtensionMethod) return false;
        if (method.DeclaredAccessibility != Accessibility.Public) return false;
        if (method.ContainingType is not { IsStatic: true, DeclaredAccessibility: Accessibility.Public }) return false;
        if (!method.Name.StartsWith("Add", StringComparison.Ordinal)
            && !method.Name.StartsWith("With", StringComparison.Ordinal)
            && !method.Name.StartsWith("Require", StringComparison.Ordinal)) return false;
        if (method.Parameters.Length == 0) return false;

        ITypeSymbol receiver = method.Parameters[0].Type;
        return SymbolEqualityComparer.Default.Equals(receiver, services)
               || (receiver.TypeKind == TypeKind.Interface
                   && receiver.Name.StartsWith("ISnmp", StringComparison.Ordinal)
                   && receiver.Name.EndsWith("Builder", StringComparison.Ordinal));
    }

    // Exempt BY CONSTRUCTION — only when EVERY argument after the receiver is something a file cannot spell.
    private static bool TakesOnlyCode(IMethodSymbol method)
    {
        for (int i = 1; i < method.Parameters.Length; i++)
        {
            ITypeSymbol type = method.Parameters[i].Type;
            if (type is IArrayTypeSymbol array) type = array.ElementType;
            if (type.TypeKind == TypeKind.Delegate) continue;                       // a function has no file spelling
            if (type.TypeKind == TypeKind.TypeParameter) continue;                  // nor does a class
            if (type.ToDisplayString() == "System.Type") continue;                  // nor does a type
            return false;                                                           // a name, a number, a value: sayable
        }
        return true;                                                                // nothing to say: it registers services
    }

    // SymbolEqualityComparer implements IEqualityComparer<ISymbol>, not IEqualityComparer<IMethodSymbol>,
    // so the dictionaries above need this one-line adapter rather than a cast that would silently be null.
    private static class Methods
    {
        public static IEqualityComparer<IMethodSymbol> Comparer { get; } = new Adapter();

        private sealed class Adapter : IEqualityComparer<IMethodSymbol>
        {
            public bool Equals(IMethodSymbol? x, IMethodSymbol? y) => SymbolEqualityComparer.Default.Equals(x, y);
            public int GetHashCode(IMethodSymbol obj) => SymbolEqualityComparer.Default.GetHashCode(obj);
        }
    }

    private static string Describe(IMethodSymbol verb)
        => verb.ContainingType.Name + "." + verb.Name
           + "(" + string.Join(", ", verb.Parameters.Skip(1).Select(p => p.Type.Name)) + ")";
}
