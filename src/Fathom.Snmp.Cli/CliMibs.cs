// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.CommandLine;
using System.Security.Cryptography;

namespace Fathom.Cli;

/// <summary>
/// <b><c>fathom mib</c>: the module's <c>Import-SnmpMib</c>, and the caches it writes.</b> The compiler, the store and
/// their checks are the SDK's (<see cref="MibAssemblyCompiler"/>, <see cref="MibAssemblyStore"/>); these verbs say what
/// they did, one line a module, and exit 0 when everything held, 1 when a MIB or an assembly did not.
/// </summary>
internal sealed partial class CliApp
{
    private MibAssemblyScope Scope(ParseResult parse)
        => parse.GetValue(_syntax.MibScope) is "all-users" ? MibAssemblyScope.AllUsers : MibAssemblyScope.CurrentUser;

    // list, verify and remove look in both caches unless told which: the machine's first, as the loader reads them.
    private MibAssemblyScope[] Scopes(ParseResult parse) => parse.GetValue(_syntax.MibScopeOnly) switch
    {
        "all-users" => [MibAssemblyScope.AllUsers],
        "current-user" => [MibAssemblyScope.CurrentUser],
        _ => [MibAssemblyScope.AllUsers, MibAssemblyScope.CurrentUser],
    };

    private static string Said(MibAssemblyScope scope) => scope is MibAssemblyScope.AllUsers ? "all-users" : "current-user";

    /// <summary><c>mib import</c>: a file, or every MIB in a directory, compiled into a scope's cache.</summary>
    internal async Task<int> MibImportAsync(ParseResult parse, CancellationToken cancellationToken)
    {
        string path = Path.GetFullPath(parse.GetValue(_syntax.MibSource)!);
        bool directory = Directory.Exists(path);
        if (!directory && !File.Exists(path)) throw new FileNotFoundException($"Cannot find path '{path}' because it does not exist.");

        // A directory is a vendor's set: each file finds what it imports among the others.
        string[] files = directory ? [.. MibDirectoryLoader.Files(path)] : [path];
        MibAssemblyScope scope = Scope(parse);
        var compiler = new MibAssemblyCompiler();
        int failed = 0;
        foreach (string file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var said = new List<SmiDiagnostic>();
                MibAssemblyManifest manifest = compiler.Compile(file, scope, search: directory ? files : null, diagnostics: said, cancellationToken: cancellationToken);
                await WarnAsync(parse, file, said).ConfigureAwait(false);
                if (manifest.Modules.Count == 0)
                {
                    await NoteAsync(parse, $"{Path.GetFileName(file)}: textual conventions or macros only, nothing to compile; the modules that import it use them").ConfigureAwait(false);
                    continue;
                }

                await _out.WriteLineAsync($"{string.Join(", ", manifest.Modules)}\t{Said(scope)}\t{Path.Combine(MibAssemblyStore.Entry(scope, file), manifest.Assembly)}").ConfigureAwait(false);
            }
            catch (MibCompileException refused)
            {
                // One file that does not compile is said and the rest still do: a directory is a corpus.
                failed++;
                await _error.WriteLineAsync($"fathom: {Path.GetFileName(file)}: {refused.Message}").ConfigureAwait(false);
            }
        }

        return failed == 0 ? CliExit.Done : CliExit.Failed;
    }

    // What a compile said and still compiled (beta MIB-008), on stderr, at the file and line: quiet keeps it back, as it
    // does every note. What did not compile is not here -- it is the refusal, said whatever --quiet says.
    private async Task WarnAsync(ParseResult parse, string file, IEnumerable<SmiDiagnostic> said)
    {
        if (parse.GetValue(_syntax.Quiet)) return;
        foreach (SmiDiagnostic diagnostic in said)
            await _error.WriteLineAsync(
                $"fathom: {Path.GetFileName(file)}{(diagnostic.Line is int line ? $" line {line}" : "")}: warning: "
                + (diagnostic.Symbol is null ? diagnostic.Message : $"{diagnostic.Symbol}: {diagnostic.Message}")).ConfigureAwait(false);
    }

    /// <summary>One cache entry, checked: what <c>list</c>, <c>verify</c> and <c>remove</c> work from.</summary>
    private sealed record CacheEntry(MibAssemblyScope Scope, string Directory, MibAssemblyState State, MibAssemblyManifest? Manifest, string Reason);

    private IEnumerable<CacheEntry> Entries(ParseResult parse)
    {
        foreach (MibAssemblyScope scope in Scopes(parse))
        {
            IReadOnlyList<ECDsa> keys = MibAssemblyStore.PublicKeys(scope);
            string? distrusted = MibAssemblyStore.Distrusted(scope);                    // why every entry here is refused, when it is the key
            foreach (string entry in MibAssemblyStore.Entries(scope))
            {
                MibAssemblyState state = MibAssemblyStore.Check(entry, keys, out MibAssemblyManifest? manifest, out _, out string reason);
                yield return new CacheEntry(scope, entry, state, manifest, state is MibAssemblyState.Refused && distrusted is not null ? distrusted : reason);
            }
        }
    }

    /// <summary><c>mib list</c>: every compiled assembly in the caches, with whether it holds.</summary>
    internal async Task<int> MibListAsync(ParseResult parse, CancellationToken cancellationToken)
    {
        await using CliRecordWriter output = CliRecordWriter.Create(Format(parse), _out, ["modules", "scope", "state", "source", "assembly"]);
        foreach (CacheEntry entry in Entries(parse))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string modules = entry.Manifest is null ? "(unverified)" : string.Join(", ", entry.Manifest.Modules);
            string source = entry.Manifest is { Sources.Count: > 0 } held ? held.Sources[0].Path : "";
            string assembly = entry.Manifest is null ? entry.Directory : Path.Combine(entry.Directory, entry.Manifest.Assembly);
            await output.WriteAsync(new CliRecord(
                $"{modules}\t{Said(entry.Scope)}\t{entry.State.ToString().ToLowerInvariant()}\t{source}",
                modules, Said(entry.Scope), entry.State.ToString().ToLowerInvariant(), source, assembly)).ConfigureAwait(false);
        }

        return CliExit.Done;
    }

    /// <summary><c>mib verify</c>: 0 when every assembly holds; 1, with each that does not and why.</summary>
    internal async Task<int> MibVerifyAsync(ParseResult parse, CancellationToken cancellationToken)
    {
        int checkedCount = 0, bad = 0;
        foreach (CacheEntry entry in Entries(parse))
        {
            cancellationToken.ThrowIfCancellationRequested();
            checkedCount++;
            if (entry.State is MibAssemblyState.Current) continue;
            bad++;
            string what = entry.Manifest is null ? entry.Directory : string.Join(", ", entry.Manifest.Modules);
            await _error.WriteLineAsync($"fathom: {what} ({Said(entry.Scope)}): {entry.State.ToString().ToLowerInvariant()}: {entry.Reason}").ConfigureAwait(false);
        }

        await _out.WriteLineAsync($"{checkedCount - bad} of {checkedCount} compiled MIB assembl{(checkedCount == 1 ? "y holds" : "ies hold")}").ConfigureAwait(false);
        return bad == 0 ? CliExit.Done : CliExit.Failed;
    }

    /// <summary><c>mib remove</c>: a module's entries deleted from a cache, after asking.</summary>
    internal async Task<int> MibRemoveAsync(ParseResult parse, CancellationToken cancellationToken)
    {
        string module = parse.GetValue(_syntax.MibModule)!;
        CacheEntry[] matches = [.. Entries(parse).Where(entry => entry.Manifest?.Modules.Contains(module, StringComparer.Ordinal) == true)];
        if (matches.Length == 0) throw new ArgumentException($"no compiled module '{module}' in {(Scopes(parse) is [MibAssemblyScope only] ? $"the {Said(only)} cache" : "either cache")}; fathom mib list says what there is");

        foreach (CacheEntry entry in matches)
        {
            string said = $"{string.Join(", ", entry.Manifest!.Modules)} ({Said(entry.Scope)}, compiled from {entry.Manifest.Sources[0].Path})";
            if (parse.GetValue(_syntax.WhatIf))
            {
                await _out.WriteLineAsync($"what if: remove {said}").ConfigureAwait(false);
                continue;
            }

            if (!parse.GetValue(_syntax.Yes))
            {
                if (!_terminal.IsInteractive)
                    throw new InvalidOperationException("remove deletes a compiled module, and there is no terminal to ask on: add --yes to remove without asking, or --what-if to see what would be removed");
                if (!await ConfirmedAsync($"remove {said}?", cancellationToken).ConfigureAwait(false))
                {
                    await NoteAsync(parse, "nothing removed").ConfigureAwait(false);
                    continue;
                }
            }

            try
            {
                MibAssemblyStore.Remove(entry.Directory);
            }
            catch (IOException held) when (held is not DirectoryNotFoundException)
            {
                // Waited out for 3.1 s already (MibAssemblyStore.Remove): whatever holds it is still holding it.
                return await FailedAsync(CliExit.Failed,
                    $"{entry.Manifest.Modules[0]} is held open by another process (an antivirus scan, or a Fathom reading it) and stayed so ({held.Message}): try again when it lets go").ConfigureAwait(false);
            }
            catch (UnauthorizedAccessException denied)
            {
                // The machine's cache is the administrator's to write, as the machine's modules are.
                return await FailedAsync(CliExit.Failed,
                    $"{entry.Manifest.Modules[0]} is in the {Said(entry.Scope)} cache, which this account may not write ({denied.Message}): "
                    + (entry.Scope is MibAssemblyScope.AllUsers ? "run elevated (sudo, or an elevated prompt), or remove your own with --scope current-user" : "check who owns it")).ConfigureAwait(false);
            }

            await _out.WriteLineAsync($"removed {said}").ConfigureAwait(false);
        }

        return CliExit.Done;
    }

    /// <summary><c>mib key</c>: a P-256 key pair for building MIB assemblies to ship.</summary>
    internal async Task<int> MibKeyAsync(ParseResult parse, CancellationToken cancellationToken)
    {
        string path = Path.GetFullPath(parse.GetValue(_syntax.KeyOut)!);
        if (File.Exists(path)) throw new ArgumentException($"{path} exists, and a signing key is never overwritten: choose another --out");

        // Made owner-only, not made and then narrowed: between the two another account on the machine could open it.
        var owned = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) owned.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await using (var file = new FileStream(path, owned))
        await using (var writer = new StreamWriter(file))
            await writer.WriteAsync(key.ExportPkcs8PrivateKeyPem()).ConfigureAwait(false);

        // The public half is what a machine trusts: printed, ready for Mibs:TrustedKeys. The private half stays in the file.
        await _out.WriteAsync(key.ExportSubjectPublicKeyInfoPem()).ConfigureAwait(false);
        await _out.WriteLineAsync().ConfigureAwait(false);
        await NoteAsync(parse, $"the private key is in {path}: keep it secret (a CI secret); the public key above goes in Mibs:TrustedKeys").ConfigureAwait(false);
        return CliExit.Done;
    }

    /// <summary><c>mib build</c>: a MIB built into a folder to ship, signed with the given key.</summary>
    internal async Task<int> MibBuildAsync(ParseResult parse, CancellationToken cancellationToken)
    {
        string source = parse.GetValue(_syntax.MibFile)!;
        string output = parse.GetValue(_syntax.BuildOut)!;
        string keyPath = parse.GetValue(_syntax.SigningKey)!;
        if (!File.Exists(keyPath)) throw new FileNotFoundException($"Cannot find path '{Path.GetFullPath(keyPath)}' because it does not exist.");

        using var key = ECDsa.Create();
        try { key.ImportFromPem(await File.ReadAllTextAsync(keyPath, cancellationToken).ConfigureAwait(false)); }
        catch (ArgumentException bad) { throw new FormatException($"{keyPath} is not a PEM private key, as fathom mib key writes: {bad.Message}", bad); }

        var said = new List<SmiDiagnostic>();
        MibAssemblyManifest manifest = MibAssemblyCompiler.Build(source, output, key, diagnostics: said, cancellationToken: cancellationToken);
        await WarnAsync(parse, source, said).ConfigureAwait(false);
        await _out.WriteLineAsync($"{string.Join(", ", manifest.Modules)}\t{Path.Combine(Path.GetFullPath(output), manifest.Assembly)}").ConfigureAwait(false);
        await NoteAsync(parse, $"name {Path.GetFullPath(output)} in Mibs:Assemblies, and trust the key's public half in Mibs:TrustedKeys").ConfigureAwait(false);
        return CliExit.Done;
    }
}
