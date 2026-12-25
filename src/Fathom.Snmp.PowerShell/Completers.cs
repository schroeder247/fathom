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
/// Tab-completion for MIB object names, from the session's config. This is what makes the shell an
/// explorer: type <c>Get-SnmpValue core-1 sys</c>&lt;Tab&gt; and the config offers <c>sysDescr</c>,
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
        return Complete(wordToComplete, FathomCompletion.Config(fakeBoundParameters));   // validated here, so a null throws at the call rather than at the first MoveNext
    }

    private static IEnumerable<CompletionResult> Complete(string wordToComplete, FathomHost fathom)
    {
        // A dotted OID resolves too, but a caller typing digits wants no name list.
        if (wordToComplete.Length > 0 && (char.IsDigit(wordToComplete[0]) || wordToComplete[0] == '.')) yield break;

        string prefix = wordToComplete.Trim('"', '\'');
        SnmpMib mib = fathom.Mib;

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
/// Tab-completion for module names, from the corpus the config holds: <c>Get-SnmpMibNode -Module IF</c>
/// &lt;Tab&gt; offers <c>IF-MIB</c>, and the tooltip says how much it defines.
/// </summary>
public sealed class MibModuleCompleter : IArgumentCompleter
{
    /// <inheritdoc/>
    public IEnumerable<CompletionResult> CompleteArgument(
        string commandName, string parameterName, string wordToComplete, CommandAst commandAst, IDictionary fakeBoundParameters)
    {
        ArgumentNullException.ThrowIfNull(wordToComplete);
        return Complete(wordToComplete, FathomCompletion.Config(fakeBoundParameters));
    }

    private static IEnumerable<CompletionResult> Complete(string wordToComplete, FathomHost fathom)
    {
        string prefix = wordToComplete.Trim('"', '\'');
        foreach ((string name, MibModule module) in fathom.Mib.Modules
            .OrderBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            yield return new CompletionResult(name, name, CompletionResultType.ParameterValue, $"{name} — {module.Count} object(s)");
        }
    }
}

/// <summary>
/// Tab-completion for target names, from the session's config: every target the config declares, at
/// whatever depth. <c>Get-SnmpValue -Target co</c>&lt;Tab&gt; offers <c>core-1</c>; the tooltip is where it is.
/// </summary>
public sealed class SnmpTargetCompleter : IArgumentCompleter
{
    /// <inheritdoc/>
    public IEnumerable<CompletionResult> CompleteArgument(
        string commandName, string parameterName, string wordToComplete, CommandAst commandAst, IDictionary fakeBoundParameters)
    {
        ArgumentNullException.ThrowIfNull(wordToComplete);
        return Complete(wordToComplete, FathomCompletion.Config(fakeBoundParameters));
    }

    private static IEnumerable<CompletionResult> Complete(string wordToComplete, FathomHost fathom)
    {
        string prefix = wordToComplete.Trim('"', '\'');
        foreach (SnmpTarget target in fathom.Environments.Targets.Select(node => node.Target))
        {
            if (!target.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            string text = target.Name.Any(char.IsWhiteSpace) ? $"'{CodeGeneration.EscapeSingleQuotedStringContent(target.Name)}'" : target.Name;
            yield return new CompletionResult(text, target.Name, CompletionResultType.ParameterValue, $"{SnmpAddress.Describe(target.EndPoint)} — {target.Version}");
        }

        // A scope's path is each of its targets.
        foreach ((string path, string tooltip) in FathomNameCompleter.Scopes(fathom, null).Where(scope => scope.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            yield return new CompletionResult(path.Any(char.IsWhiteSpace) ? $"'{CodeGeneration.EscapeSingleQuotedStringContent(path)}'" : path, path, CompletionResultType.ParameterValue, tooltip);
    }
}

/// <summary>
/// Tab-completion for the session's names that are not devices: an environment (<c>-Environment</c>), a scope's path
/// (<c>-Scope acme/hq</c>, or beneath the <c>-Environment</c> already given), a USM user (<c>-User</c>), a sink kind
/// (<c>-Kind</c>), a watch (<c>-Watch</c>), a policy, a sink, a receiver, and a noun's own <c>-Name</c>, each from the
/// config as it stands.
/// </summary>
public sealed class FathomNameCompleter : IArgumentCompleter
{
    /// <inheritdoc/>
    public IEnumerable<CompletionResult> CompleteArgument(
        string commandName, string parameterName, string wordToComplete, CommandAst commandAst, IDictionary fakeBoundParameters)
    {
        ArgumentNullException.ThrowIfNull(parameterName);
        ArgumentNullException.ThrowIfNull(wordToComplete);
        FathomHost fathom = FathomCompletion.Config(fakeBoundParameters);
        string prefix = wordToComplete.Trim('"', '\'');
        IEnumerable<(string Name, string Tooltip)> names = parameterName switch
        {
            "Environment" => Environments(fathom),
            "Scope" => Scopes(fathom, fakeBoundParameters?["Environment"] as string),
            "User" or "WriteUsers" => Users(fathom),
            "Path" => Scopes(fathom, fakeBoundParameters?["Environment"] as string),
            "Policies" or "Exempt" => Policies(fathom),
            "Sinks" => Sinks(fathom),
            // A noun's own name, by the noun: every one of them offered nothing but the agent's and the store's (beta PSB-006).
            "Name" => commandName?.Split('-')[^1].ToUpperInvariant() switch
            {
                "FATHOMENVIRONMENT" => Environments(fathom),
                "SNMPTARGET" => fathom.Environments.Targets.Select(node => (node.Target.Name, SnmpAddress.Describe(node.Target.EndPoint))),
                "SNMPUSER" => Users(fathom),
                "FATHOMWATCH" => Watches(fathom),
                "FATHOMPOLICY" => Policies(fathom),
                "FATHOMSINK" => Sinks(fathom),
                "SNMPAGENT" => fathom.Options.Agents.Select(agent => (agent.Key, $"bound to {agent.Value.Bind}")),
                "FATHOMSECRETSTORE" => fathom.Options.Secrets.Select(store => (store.Key, $"a {store.Value.Kind} store")),
                "FATHOMSECRET" => Secrets(fathom),
                _ => [],
            },
            "Kind" when commandName?.EndsWith("FathomSecretStore", StringComparison.OrdinalIgnoreCase) is true
                => FathomSecretStoreKind.BuiltIn.Concat(fathom.Services.GetServices<FathomSecretStoreKind>()).Select(kind => (kind.Kind, "a registered secret store kind")),
            "Kind" => fathom.Services.GetServices<FathomSinkKind>().Select(kind => (kind.Kind, "a registered sink kind")),
            "Receiver" => fathom.Options.Receivers.Select(receiver => (receiver.Key, $"bound to {receiver.Value.Bind}")),
            "Watch" => Watches(fathom),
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

    private static IEnumerable<(string Name, string Tooltip)> Environments(FathomHost fathom)
        => fathom.Environments.Scopes.Select(environment => (environment.Name, $"{environment.Targets.Count} target(s)"));

    private static IEnumerable<(string Name, string Tooltip)> Users(FathomHost fathom)
        => (fathom.Options.Security?.Users ?? []).Select(user => (user.Name, $"{user.Auth}/{user.Priv}"));

    private static IEnumerable<(string Name, string Tooltip)> Watches(FathomHost fathom)
        => fathom.Options.Watches.Select(watch => (watch.Key, watch.Value.Where ?? "every sample"));

    private static IEnumerable<(string Name, string Tooltip)> Policies(FathomHost fathom)
        => fathom.Options.Policies.Select(policy => (policy.Key, policy.Value.When is { } when ? $"{policy.Value.Effect} when {when}" : $"{policy.Value.Effect}"));

    private static IEnumerable<(string Name, string Tooltip)> Sinks(FathomHost fathom)
        => fathom.Options.Sinks.Select(sink => (sink.Key, $"a {sink.Value.Kind} sink"));

    // By name alone, and nothing when a store will not say: a completion asks nobody to unlock one.
    private static IEnumerable<(string Name, string Tooltip)> Secrets(FathomHost fathom)
    {
        try { return FathomSecretVault.List(fathom.Options).Select(entry => ($"{entry.Reference.Store}/{entry.Reference.Path}", entry.Saved ? $"saved, {entry.Kind}" : "referred to, and not saved")); }
        catch (Exception unread) when (unread is InvalidOperationException or PlatformNotSupportedException) { return []; }
    }

    // Every scope as a path (`acme`, `acme/hq`, `acme/hq/rack-4`), or beneath an environment already given.
    internal static IEnumerable<(string Name, string Tooltip)> Scopes(FathomHost fathom, string? environment)
    {
        foreach (IFathomScope root in fathom.Environments.Scopes)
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

/// <summary>What every completer here asks first: whose names.</summary>
internal static class FathomCompletion
{
    /// <summary>The config the command line names with <c>-Config</c>, as the command itself will use it; the session's when it names none.</summary>
    /// <param name="bound">The parameters the shell could read off the line so far.</param>
    public static FathomHost Config(IDictionary? bound)
        => (bound?["Config"] is PSObject wrapped ? wrapped.BaseObject : bound?["Config"]) as FathomHost
            ?? FathomHosts.Current(Runspace.DefaultRunspace);
}
