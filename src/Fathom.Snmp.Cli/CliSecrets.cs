// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.CommandLine;

namespace Fathom.Cli;

/// <summary>
/// <c>fathom secret</c>: the secrets a config refers to, kept in the operating system's own store. None of these commands
/// prints a secret, and none takes one as a word of the command line, which the process list and the shell's history keep.
/// The configuration is composed unread: what a secret is matters to none of them, and one that is missing is why they are run.
/// </summary>
internal sealed partial class CliApp
{
    /// <summary><c>secret init</c>: a store declared in the config's file. The config is not composed: one that already refers to the store does not compose without it.</summary>
    internal async Task<int> SecretInitAsync(ParseResult parse, CancellationToken cancellationToken)
    {
        string path = parse.GetValue(_syntax.Config)!;
        if (!File.Exists(path) || Path.GetExtension(path).ToUpperInvariant() is not (".YAML" or ".YML" or ".JSON"))
            throw new ArgumentException($"'{path}': secret init puts a line in a YAML or a JSON file");
        string store = parse.GetRequiredValue(_syntax.NewSecretStore);
        string kind = parse.GetValue(_syntax.SecretKind) ?? FathomSystemSecrets.Kind;
        string text = FathomConfigText.AddSecretStore(await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false), store, kind);
        FathomConfigFile.Write(path, text, secret: false);
        await _out.WriteLineAsync($"{path}: declares the store '{store}' ({kind})").ConfigureAwait(false);
        await NoteAsync(parse, $"save a secret with fathom secret set {store}/<name>, and refer to it as secret://{store}/<name>").ConfigureAwait(false);
        return CliExit.Done;
    }

    /// <summary><c>secret set</c>: a secret typed twice, unseen, or read from a pipe, into the store its reference names.</summary>
    internal Task<int> SecretSetAsync(ParseResult parse, CancellationToken cancellationToken) => WithReachAsync(parse, async reach =>
    {
        FathomSecretReference reference = Referred(parse.GetRequiredValue(_syntax.SecretToSet)[0]);
        // Everything that can be refused is, before anyone is asked to type.
        FathomSecretVault vault = FathomSecretVault.Open(reach.Fathom.Options, reference);
        string secret;
        if (AskSecret is { } ask)
        {
            secret = await ask($"secret for {reference}", cancellationToken).ConfigureAwait(false) ?? string.Empty;
            if (await ask("the same again", cancellationToken).ConfigureAwait(false) != secret)
                return await FailedAsync(CliExit.Usage, "the two are not the same; nothing saved").ConfigureAwait(false);
        }
        else
        {
            // All of it, so a second line is refused and not left off. The one line end is the pipe's: echo writes it.
            secret = await _input.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            secret = secret.EndsWith("\r\n", StringComparison.Ordinal) ? secret[..^2] : secret.EndsWith('\n') ? secret[..^1] : secret;
            // What a byte that is not UTF-8 was read as: saved, it would be another secret than the one that was sent.
            if (secret.Contains('\uFFFD', StringComparison.Ordinal)) return await FailedAsync(CliExit.Usage, "what was piped is not UTF-8 text; nothing saved").ConfigureAwait(false);
        }

        try { vault.Set(reference.Path, secret); }
        catch (InvalidOperationException refused) { return await FailedAsync(CliExit.Failed, refused.Message).ConfigureAwait(false); }

        await _out.WriteLineAsync($"saved {reference} ({vault.Kind})").ConfigureAwait(false);
        if (!FathomSecretVault.IsReferredTo(reach.Fathom.Options, reference))
            await NoteAsync(parse, $"the config does not refer to it yet; write {reference} where the secret would be").ConfigureAwait(false);
        return CliExit.Done;
    }, cancellationToken);

    /// <summary><c>secret list</c>: what is saved and what is referred to, by name.</summary>
    internal Task<int> SecretListAsync(ParseResult parse, CancellationToken cancellationToken) => WithReachAsync(parse, async reach =>
    {
        IReadOnlyList<FathomSecretEntry> entries;
        string? store = parse.GetValue(_syntax.SecretStoreOnly);
        try { entries = FathomSecretVault.List(reach.Fathom.Options, store); }
        catch (InvalidOperationException unread) { return await FailedAsync(CliExit.Failed, unread.Message).ConfigureAwait(false); }

        CliOutputFormat format = Format(parse);
        if (entries.Count > 0 || format is not CliOutputFormat.Text)
        {
            await using CliRecordWriter output = CliRecordWriter.Create(format is CliOutputFormat.Text ? CliOutputFormat.Table : format, _out, ["secret", "kind", "state"]);
            foreach (FathomSecretEntry entry in entries)
                await output.WriteAsync(new CliRecord(null, entry.Reference.ToString(), entry.Kind, entry.Saved ? entry.Used ? "in use" : "not referred to" : "missing")).ConfigureAwait(false);
        }

        if (entries.Count == 0)
        {
            await NoteAsync(parse, store is null && !reach.Fathom.Options.Secrets.Values.Any(declared => FathomSystemSecrets.Kinds.Contains(declared.Kind, StringComparer.OrdinalIgnoreCase))
                ? "the config declares no store of the operating system's; fathom secret init <store> does" : "no secret saved, and none referred to").ConfigureAwait(false);
        }

        return CliExit.Done;
    }, cancellationToken);

    /// <summary><c>secret remove</c>: one secret out of its store, after asking.</summary>
    internal Task<int> SecretRemoveAsync(ParseResult parse, CancellationToken cancellationToken) => WithReachAsync(parse, async reach =>
    {
        FathomSecretReference reference = Referred(parse.GetRequiredValue(_syntax.SecretToRemove));
        FathomSecretVault vault = FathomSecretVault.Open(reach.Fathom.Options, reference.Store);
        // The one thing worth knowing before it is gone: a start after this is refused.
        string said = FathomSecretVault.IsReferredTo(reach.Fathom.Options, reference) ? $"{reference}, which the config refers to and will not start without" : reference.ToString();
        try
        {
            if (!vault.Contains(reference.Path))
                return await FailedAsync(CliExit.Usage, $"'{reference}' is not saved; fathom secret list says what is").ConfigureAwait(false);
            if (parse.GetValue(_syntax.WhatIf))
            {
                await _out.WriteLineAsync($"what if: remove {said}").ConfigureAwait(false);
                return CliExit.Done;
            }

            if (!parse.GetValue(_syntax.Yes))
            {
                if (!_terminal.IsInteractive)
                    throw new ArgumentException("remove deletes a secret for good, and there is no terminal to ask on: add --yes to remove without asking, or --what-if to see what would be removed");
                if (!await ConfirmedAsync($"remove {said}?", cancellationToken).ConfigureAwait(false))
                {
                    await NoteAsync(parse, "nothing removed").ConfigureAwait(false);
                    return CliExit.Done;
                }
            }

            vault.Remove(reference.Path);
        }
        catch (InvalidOperationException refused) { return await FailedAsync(CliExit.Failed, refused.Message).ConfigureAwait(false); }

        await _out.WriteLineAsync($"removed {reference}").ConfigureAwait(false);
        return CliExit.Done;
    }, cancellationToken);

    // As the config writes it, or without the scheme.
    private static FathomSecretReference Referred(string word) => FathomSecretReference.Parse(FathomSecretReference.Is(word) ? word : $"secret://{word}");
}
