// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.CommandLine;
using Fathom.Snmp;

namespace Fathom.Cli;

/// <summary>
/// <b><c>fathom compare</c>: what is not as it was.</b> Each side is a recording (<c>fathom record</c>'s file) or a device
/// read now, folded to the SDK's variable set, and the answer is the SDK's own difference of two
/// (<see cref="SnmpVariableSet.Diff"/>) -- what <c>Compare-SnmpValue</c> says in PowerShell.
/// </summary>
internal sealed partial class CliApp
{
    private const string Internet = "1.3.6.1";

    /// <summary><c>compare</c>: the objects that changed, appeared or went between two sides; nothing when they are the same.</summary>
    internal Task<int> CompareAsync(ParseResult parse, CancellationToken cancellationToken) => WithReachAsync(parse, async reach =>
    {
        string before = parse.GetValue(_syntax.Before)!, after = parse.GetValue(_syntax.After)!;
        SnmpObjectReference? within = parse.GetValue(_syntax.CompareSubtree) is { } named ? reach.Mib.Resolve(named) : default(SnmpObjectReference?);   // a bare null would convert through string
        SnmpVariableSet? was = Recorded(before), now = Recorded(after);

        // A device is asked for what the recording across from it holds: one of ifTable alone says nothing of the rest, and
        // all of the rest would read as new.
        SnmpObjectReference live = within ?? ((was ?? now) is { Count: > 0 } held ? new SnmpObjectReference(Extent(held)) : reach.Mib.Resolve(Internet));
        Task<SnmpVariableSet> earlier = ReadAsync(before, was), later = ReadAsync(after, now);
        await Task.WhenAll(earlier, later).ConfigureAwait(false);
        SnmpVariableDiff diff = (await earlier.ConfigureAwait(false)).Diff(await later.ConfigureAwait(false));

        bool counters = !parse.GetValue(_syntax.ExcludeCounters);
        (Oid Oid, string Change, string Text, string? Before, string? After)[] rows =
        [
            .. diff.Removed.Where(entry => Kept(entry.Value)).Select(entry => (entry.Oid, "removed", $"- {entry.Name} = {Shown(entry.Oid, entry.Value)}", (string?)Shown(entry.Oid, entry.Value), (string?)null)),
            .. diff.Added.Where(entry => Kept(entry.Value)).Select(entry => (entry.Oid, "added", $"+ {entry.Name} = {Shown(entry.Oid, entry.Value)}", (string?)null, (string?)Shown(entry.Oid, entry.Value))),
            .. diff.Changed.Where(delta => Kept(delta.From) || Kept(delta.To)).Select(delta => (delta.Oid, "changed", $"~ {delta.Name}: {Shown(delta.Oid, delta.From)} -> {Shown(delta.Oid, delta.To)}", (string?)Shown(delta.Oid, delta.From), (string?)Shown(delta.Oid, delta.To))),
        ];
        await using (CliRecordWriter output = CliRecordWriter.Create(Format(parse), _out, ["change", "object", "before", "after"]))
        {
            foreach ((Oid oid, string change, string text, string? from, string? to) in rows.OrderBy(static row => row.Oid))
                await output.WriteAsync(new CliRecord(text, change, reach.Mib.Describe(oid), from, to)).ConfigureAwait(false);
        }

        if (rows.Length == 0) await NoteAsync(parse, $"{before} and {after} are the same{(counters ? string.Empty : ", counters aside")}").ConfigureAwait(false);
        return CliExit.Done;

        bool Kept(SnmpValue value) => counters || value.Type is not (SmiType.Counter32 or SmiType.Counter64);

        string Shown(Oid oid, SnmpValue value) => reach.Mib.Format(value, reach.Mib.Find(oid));

        // A word that is a file is a recording; a device's name that is a file's too is reached by its address.
        SnmpVariableSet? Recorded(string word)
        {
            if (File.Exists(word)) return SnmpRecording.LoadSnmprec(word, reach.Mib);
            return Path.GetExtension(word) is ".snmprec" ? throw new FileNotFoundException($"the recording '{word}' does not exist", word) : null;
        }

        async Task<SnmpVariableSet> ReadAsync(string word, SnmpVariableSet? recorded)
        {
            if (recorded is not null) return within is { } one ? recorded.Subtree(one) : recorded;
            await using CliSource at = await reach.AtAsync(word, cancellationToken).ConfigureAwait(false);
            if (at.Source is IFathomScope and not IFathomTargetNode)
                throw new ArgumentException($"'{word}' is a scope; compare sets one device or recording against another");
            return await at.Source.GetSubtreeAsync(live, reach.Mib, cancellationToken).ConfigureAwait(false);
        }
    }, cancellationToken);

    /// <summary>The branch a recording was read from, as far as what it holds tells: the deepest every object of it is beneath.</summary>
    /// <param name="recorded">The recording.</param>
    internal static Oid Extent(SnmpVariableSet recorded)
    {
        Oid first = recorded.Keys.Min(), last = recorded.Keys.Max();
        int shared = 0;
        while (shared < first.Length - 1 && shared < last.Length && first[shared] == last[shared]) shared++;
        return Oid.Create([.. first.Take(shared)]);
    }
}
