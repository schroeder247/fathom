// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.CommandLine;
using System.CommandLine.Completions;

namespace Fathom.Cli;

/// <summary>
/// <b><c>fathom completion</c>: Tab, in a shell.</b> The completions are System.CommandLine's own
/// (<see cref="ParseResult.GetCompletions(int?)"/>) over the tree <see cref="CliSyntax"/> declares -- commands,
/// options, the values an option takes -- and the MIB's names wherever an object is written. A shell gets them by
/// calling back: the script <c>completion</c> prints registers a function that hands the line as it stands to the
/// hidden <c>complete</c> command and offers what that prints, so the script never goes stale against the binary.
/// </summary>
internal sealed partial class CliApp
{
    /// <summary><c>completion</c>: the script for a shell, to be sourced or installed where the shell looks.</summary>
    internal async Task<int> CompletionAsync(ParseResult parse, CancellationToken cancellationToken)
    {
        await _out.WriteAsync(parse.GetRequiredValue(_syntax.Shell) switch
        {
            "bash" => Bash,
            "zsh" => Zsh,
            "fish" => Fish,
            _ => Pwsh,
        }).ConfigureAwait(false);
        return CliExit.Done;
    }

    /// <summary><c>complete</c>: what could come at the cursor of a command line, one completion a line.</summary>
    internal async Task<int> CompleteAsync(ParseResult parse, CancellationToken cancellationToken)
    {
        // The line as the shell holds it, the program's own name first, which the parser passes over. A shell that
        // trims the line reports a cursor past its end: the space it trimmed is what says a new word has begun.
        string line = string.Join(' ', parse.GetValue(_syntax.Line) ?? []);
        int position = Math.Max(0, parse.GetValue(_syntax.Position) ?? line.Length);
        if (position > line.Length) line = line.PadRight(position);

        foreach (CompletionItem completion in _syntax.Root.Parse(line, _syntax.Parser).GetCompletions(position))
            await _out.WriteLineAsync(completion.InsertText ?? completion.Label).ConfigureAwait(false);
        return CliExit.Done;
    }

    /// <summary>
    /// The MIB names a word could become: what the embedded modules and the imported ones define. Nothing for no
    /// word at all -- every name there is, is not a completion.
    /// </summary>
    /// <param name="word">The word so far.</param>
    internal static IEnumerable<string> Names(string word)
        => string.IsNullOrEmpty(word)
            ? []
            : CliReach.Imported(SnmpMib.Default).Select(node => node.Name)
                .Where(name => name.StartsWith(word, StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal);

    private const string Bash = """
        # fathom's completion for bash. Install it where bash-completion looks:
        #   fathom completion bash > ~/.local/share/bash-completion/completions/fathom
        # or source it from ~/.bashrc:  source <(fathom completion bash)
        _fathom_complete() {
            local IFS=$'\n' word="${COMP_WORDS[COMP_CWORD]}" candidates
            candidates=$(fathom complete --position "$COMP_POINT" "$COMP_LINE" 2>/dev/null)
            COMPREPLY=($(compgen -W "$candidates" -- "$word"))
        }
        complete -o default -F _fathom_complete fathom

        """;

    private const string Zsh = """
        #compdef fathom
        # fathom's completion for zsh. Install it on the function path:
        #   fathom completion zsh > "${fpath[1]}/_fathom"
        # or source it from ~/.zshrc, after compinit:  source <(fathom completion zsh)
        _fathom() {
            local -a candidates
            candidates=(${(f)"$(fathom complete --position "$CURSOR" "$BUFFER" 2>/dev/null)"})
            if (( ${#candidates} )); then compadd -a candidates; else _files; fi
        }
        if [[ "${funcstack[1]}" == "_fathom" ]]; then _fathom "$@"; else compdef _fathom fathom; fi

        """;

    private const string Fish = """
        # fathom's completion for fish. Install it where fish looks:
        #   fathom completion fish > ~/.config/fish/completions/fathom.fish
        complete -c fathom -a '(fathom complete (commandline -cp) 2>/dev/null)'

        """;

    private const string Pwsh = """
        # fathom's completion for PowerShell. Add it to your profile:
        #   fathom completion pwsh >> $PROFILE
        Register-ArgumentCompleter -Native -CommandName fathom -ScriptBlock {
            param($wordToComplete, $commandAst, $cursorPosition)
            fathom complete --position $cursorPosition "$commandAst" 2>$null | ForEach-Object {
                [System.Management.Automation.CompletionResult]::new($_, $_, 'ParameterValue', $_)
            }
        }

        """;
}
