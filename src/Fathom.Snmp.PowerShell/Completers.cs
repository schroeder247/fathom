// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections;
using System.Management.Automation;
using System.Management.Automation.Language;
using System.Management.Automation.Runspaces;
using Fathom.Snmp;
using Microsoft.Extensions.DependencyInjection;

namespace Fathom.PowerShell;

/// <summary>
/// Tab-completion for MIB object names, from the session's context. This is what makes the shell an
/// explorer: type <c>Get-SnmpValue core-1 sys</c>&lt;Tab&gt; and the context offers <c>sysDescr</c>,
/// <c>sysName</c>, <c>sysUpTime</c>… — the names <c>Resolve-SnmpName</c> resolves, completed as you type,
/// each with its OID and syntax as the tooltip so completion doubles as documentation.
/// </summary>
public sealed class MibNameCompleter : IArgumentCompleter
{
    /// <inheritdoc/>
    public IEnumerable<CompletionResult> CompleteArgument(
        string commandName, string parameterName, string wordToComplete, CommandAst commandAst, IDictionary fakeBoundParameters)
    {
        ArgumentNullException.ThrowIfNull(wordToComplete);
        return Complete(wordToComplete);                          // validated here, so a null throws at the call rather than at the first MoveNext
    }

    private static IEnumerable<CompletionResult> Complete(string wordToComplete)
    {
        // A dotted OID resolves too, but a caller typing digits wants no name list.
        if (wordToComplete.Length > 0 && (char.IsDigit(wordToComplete[0]) || wordToComplete[0] == '.')) yield break;

        string prefix = wordToComplete.Trim('"', '\'');
        SnmpMib mib = FathomContexts.Current(Runspace.DefaultRunspace).Mib;

        // A path already begun completes down the tree rather than across the whole corpus:
        // `interfaces.ifTable.ifEntry.` offers that row's columns and nothing else. The corpus already
        // knows its own children, so this is the same walk the resolver does, shown a step early.
        int lastDot = prefix.LastIndexOf('.');
        if (lastDot > 0 && mib.TryResolve(prefix[..lastDot], out Oid parent))
        {
            string typed = prefix[(lastDot + 1)..];
            foreach (MibNode child in mib.Subtree(parent)
                .Where(node => node.Oid.Length == parent.Length + 1)
                .OrderBy(node => node.Name, StringComparer.OrdinalIgnoreCase))
            {
                if (!child.Name.StartsWith(typed, StringComparison.OrdinalIgnoreCase)) continue;
                string path = $"{prefix[..lastDot]}.{child.Name}";
                yield return new CompletionResult(path, child.Name, CompletionResultType.ParameterValue, Describe(child));
            }
            yield break;
        }

        // Filtered, then sorted: sorting the whole corpus on every Tab cost as much as the corpus was large.
        foreach (MibNode node in mib.Where(n => n.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).OrderBy(n => n.Name, StringComparer.OrdinalIgnoreCase))
            yield return new CompletionResult(node.Name, node.Name, CompletionResultType.ParameterValue, Describe(node));
    }

    private static string Describe(MibNode node)
        => (node.SyntaxName ?? node.Syntax?.ToString()) is { } syntax
            ? $"{node.Oid} — {node.Kind}, {syntax}"
            : $"{node.Oid} — {node.Kind}";
}

/// <summary>
/// Tab-completion for module names, from the corpus the context holds: <c>Get-SnmpMibNode -Module IF</c>
/// &lt;Tab&gt; offers <c>IF-MIB</c>, and the tooltip says how much it defines.
/// </summary>
public sealed class MibModuleCompleter : IArgumentCompleter
{
    /// <inheritdoc/>
    public IEnumerable<CompletionResult> CompleteArgument(
        string commandName, string parameterName, string wordToComplete, CommandAst commandAst, IDictionary fakeBoundParameters)
    {
        ArgumentNullException.ThrowIfNull(wordToComplete);
        return Complete(wordToComplete);
    }

    private static IEnumerable<CompletionResult> Complete(string wordToComplete)
    {
        string prefix = wordToComplete.Trim('"', '\'');
        foreach ((string name, MibModule module) in FathomContexts.Current(Runspace.DefaultRunspace).Mib.Modules
            .OrderBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            yield return new CompletionResult(name, name, CompletionResultType.ParameterValue, $"{name} — {module.Count} object(s)");
        }
    }
}

/// <summary>
/// Tab-completion for target names, from the session's context: every target the configuration declares, at
/// whatever depth. <c>Get-SnmpValue -Target co</c>&lt;Tab&gt; offers <c>core-1</c>; the tooltip is where it is.
/// </summary>
public sealed class SnmpTargetCompleter : IArgumentCompleter
{
    /// <inheritdoc/>
    public IEnumerable<CompletionResult> CompleteArgument(
        string commandName, string parameterName, string wordToComplete, CommandAst commandAst, IDictionary fakeBoundParameters)
    {
        ArgumentNullException.ThrowIfNull(wordToComplete);
        return Complete(wordToComplete);
    }

    private static IEnumerable<CompletionResult> Complete(string wordToComplete)
    {
        string prefix = wordToComplete.Trim('"', '\'');
        foreach (SnmpTarget target in FathomContexts.Current(Runspace.DefaultRunspace).Environments.Targets.Select(node => node.Target))
        {
            if (!target.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            string text = target.Name.Any(char.IsWhiteSpace) ? $"'{CodeGeneration.EscapeSingleQuotedStringContent(target.Name)}'" : target.Name;
            yield return new CompletionResult(text, target.Name, CompletionResultType.ParameterValue, $"{SnmpAddress.Describe(target.EndPoint)} — {target.Version}");
        }
    }
}

/// <summary>
/// Tab-completion for the session's names that are not devices: an environment (<c>-Environment</c>), a scope's path
/// (<c>-Scope acme/hq</c>, or beneath the <c>-Environment</c> already given), a USM user (<c>-User</c>), a sink kind
/// (<c>-Kind</c>) and a watch (<c>-Watch</c>), each from the context as it stands.
/// </summary>
public sealed class FathomNameCompleter : IArgumentCompleter
{
    /// <inheritdoc/>
    public IEnumerable<CompletionResult> CompleteArgument(
        string commandName, string parameterName, string wordToComplete, CommandAst commandAst, IDictionary fakeBoundParameters)
    {
        ArgumentNullException.ThrowIfNull(parameterName);
        ArgumentNullException.ThrowIfNull(wordToComplete);
        FathomContext context = FathomContexts.Current(Runspace.DefaultRunspace);
        string prefix = wordToComplete.Trim('"', '\'');
        IEnumerable<(string Name, string Tooltip)> names = parameterName switch
        {
            "Environment" => context.Environments.Scopes.Select(environment => (environment.Name, $"{environment.Targets.Count} target(s)")),
            "Scope" => Scopes(context, fakeBoundParameters?["Environment"] as string),
            "User" or "WriteUsers" => (context.Options.Security?.Users ?? []).Select(user => (user.Name, $"{user.Auth}/{user.Priv}")),
            "Name" when commandName?.EndsWith("SnmpAgent", StringComparison.OrdinalIgnoreCase) is true
                => context.Options.Agents.Select(agent => (agent.Key, $"bound to {agent.Value.Bind}")),
            "Kind" when commandName?.EndsWith("FathomSecretStore", StringComparison.OrdinalIgnoreCase) is true
                => FathomSecretStoreKind.BuiltIn.Concat(context.Services.GetServices<FathomSecretStoreKind>()).Select(kind => (kind.Kind, "a registered secret store kind")),
            "Name" when commandName?.EndsWith("FathomSecretStore", StringComparison.OrdinalIgnoreCase) is true
                => context.Options.Secrets.Select(store => (store.Key, $"a {store.Value.Kind} store")),
            "Kind" => context.Services.GetServices<FathomSinkKind>().Select(kind => (kind.Kind, "a registered sink kind")),
            "Receiver" => context.Options.Receivers.Select(receiver => (receiver.Key, $"bound to {receiver.Value.Bind}")),
            "Watch" => context.Options.Watches.Select(watch => (watch.Key, watch.Value.Where ?? "every sample")),
            _ => [],
        };
        return names
            .Where(name => name.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .DistinctBy(name => name.Name, StringComparer.OrdinalIgnoreCase)
            .OrderBy(name => name.Name, StringComparer.OrdinalIgnoreCase)
            .Select(name => new CompletionResult(
                name.Name.Any(char.IsWhiteSpace) ? $"'{CodeGeneration.EscapeSingleQuotedStringContent(name.Name)}'" : name.Name,
                name.Name, CompletionResultType.ParameterValue, name.Tooltip));
    }

    // Every scope as a path (`acme`, `acme/hq`, `acme/hq/rack-4`), or beneath an environment already given.
    private static IEnumerable<(string Name, string Tooltip)> Scopes(FathomContext context, string? environment)
    {
        foreach (IFathomScope root in context.Environments.Scopes)
        {
            if (environment is null) yield return (root.Name, $"{root.Targets.Count} target(s)");
            else if (!string.Equals(root.Name, environment, StringComparison.OrdinalIgnoreCase)) continue;
            foreach ((string path, IFathomScope scope) in Beneath(root, environment is null ? root.Name : null))
                yield return (path, $"{scope.Targets.Count} target(s)");
        }

        static IEnumerable<(string Path, IFathomScope Scope)> Beneath(IFathomScope parent, string? at)
        {
            foreach (IFathomScope scope in parent.Scopes)
            {
                string path = at is null ? scope.Name : $"{at}/{scope.Name}";
                yield return (path, scope);
                foreach ((string Path, IFathomScope Scope) deeper in Beneath(scope, path)) yield return deeper;
            }
        }
    }
}
