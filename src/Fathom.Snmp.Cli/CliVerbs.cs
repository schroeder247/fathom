// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.CommandLine;
using System.Globalization;
using System.Runtime.CompilerServices;
using Fathom.Snmp;

namespace Fathom.Cli;

/// <summary>The commands: each reads what its words denote and writes what came back as records.</summary>
internal sealed partial class CliApp
{
    /// <summary>A sample's columns: the record every read writes.</summary>
    private static readonly string[] SampleColumns = ["target", "object", "oid", "type", "value", "raw", "at"];

    // ── reads ──────────────────────────────────────────────────────────────────────────────────────

    /// <summary><c>get</c>: the objects, in one GET -- or with <c>--next</c> each one's successor, in one GETNEXT.</summary>
    internal Task<int> GetAsync(ParseResult parse, CancellationToken cancellationToken) => WithReachAsync(parse, async reach =>
    {
        // Names before the device: a typo is refused before a name is looked up or a datagram sent.
        SnmpObjectReference[] objects = [.. parse.GetRequiredValue(_syntax.Objects).Select(name => reach.Mib.Resolve(name))];
        await using CliSource at = await reach.AtAsync(parse.GetRequiredValue(_syntax.Target), cancellationToken).ConfigureAwait(false);
        await using CliRecordWriter output = Samples(parse);

        if (!parse.GetValue(_syntax.Next))
            return await WriteAsync(reach, at, output, at.Source.GetAsync(objects, cancellationToken)).ConfigureAwait(false);

        return await WriteAsync(reach, at, output, NextAsync(reach, at, objects, cancellationToken)).ConfigureAwait(false);
    }, cancellationToken);

    /// <summary>
    /// <c>get --next</c>'s answers. A GETNEXT is one PDU on the device's own channel: a name in the config reads
    /// that target's channel, a scope each of its targets'. It stays a loop over them because GETNEXT is a channel's verb
    /// and not a scope's (a scope answers GET, walks and queries), but it answers as the scope's own reads do: over a
    /// scope a target that does not answer is a failure in the stream, said and passed, so the command goes on to the
    /// rest and exits with the partial code as <c>get</c> does; a read of one target throws, as a read of one target does.
    /// </summary>
    private static async IAsyncEnumerable<SnmpVariableSample> NextAsync(
        CliReach reach, CliSource at, SnmpObjectReference[] objects, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        bool many = at.Source is IFathomScope and not IFathomTargetNode;
        // A read of the scope stamps where each answer is from; these are asked one by one, so they are stamped here, with
        // the node's own place where the scope is the tree's.
        Dictionary<SnmpTarget, string?> above = new(ReferenceEqualityComparer.Instance);
        if (at.Source is IFathomScope scope)
            foreach (FathomTargetNode node in scope.Targets.OfType<FathomTargetNode>())
                above[node.Target] = node.Path.LastIndexOf($".{node.Name}", StringComparison.Ordinal) is var end and > 0 ? node.Path[..end].Replace('.', '/') : null;
        foreach (SnmpTarget target in at.Targets)
        {
            List<SnmpVariableSample> answered;
            try
            {
                await using ISnmpChannel channel = at.Source as ISnmpChannel ?? reach.Fathom.Channels.Create(target);
                answered = await channel.GetNextAsync(objects, cancellationToken).ToListAsync(cancellationToken).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // over a scope whatever a target throws is its answer, said as samples; only the reader leaving ends the read
            catch (Exception failed) when (many && (failed is not OperationCanceledException || !cancellationToken.IsCancellationRequested))
#pragma warning restore CA1031
            {
                DateTimeOffset now = TimeProvider.System.GetUtcNow();
                answered = [.. objects.Select(@object => SnmpVariableSample.FromFailure(@object, failed, now))];
            }

            foreach (SnmpVariableSample sample in answered) yield return sample with { Target = sample.Target ?? target.Name, Scope = sample.Scope ?? above.GetValueOrDefault(target) };
        }
    }

    /// <summary><c>walk</c>: every object beneath the subtree; <c>--page-size</c> is each GETBULK's max-repetitions.</summary>
    internal Task<int> WalkAsync(ParseResult parse, CancellationToken cancellationToken) => WithReachAsync(parse, async reach =>
    {
        SnmpObjectReference root = reach.Mib.Resolve(parse.GetRequiredValue(_syntax.Subtree));
        await using CliSource at = await reach.AtAsync(parse.GetRequiredValue(_syntax.Target), cancellationToken, parse.GetValue(_syntax.PageSize)).ConfigureAwait(false);
        await using CliRecordWriter output = Samples(parse);
        return await WriteAsync(reach, at, output, at.Source.WalkAsync(root, cancellationToken)).ConfigureAwait(false);
    }, cancellationToken);

    /// <summary><c>table</c>: a conceptual table, one record per row; a scope answers one table per target.</summary>
    internal Task<int> TableAsync(ParseResult parse, CancellationToken cancellationToken) => WithReachAsync(parse, async reach =>
    {
        string name = parse.GetRequiredValue(_syntax.Table);
        await using CliSource at = await reach.AtAsync(parse.GetRequiredValue(_syntax.Target), cancellationToken).ConfigureAwait(false);
        bool many = at.Source is IFathomScope and not IFathomTargetNode;
        // With --columns, each is a walk of its own beside the others, and the rest of the table is never read.
        IReadOnlyList<MibNode> chosen = parse.GetValue(_syntax.Columns) is { Length: > 0 } wanted ? SnmpTable.Columns(reach.Mib, name, wanted) : [];

        // A scope's table is its one walk, folded per target here rather than by the scope's own GetTableAsync: that
        // answers a dictionary which a target that failed is simply absent from, and the command has to say which
        // targets those were and why.
        var tables = new Dictionary<string, SnmpTable>(StringComparer.OrdinalIgnoreCase);
        var dark = new List<Exception>();
        if (many)
        {
            MibNode definition = SnmpTable.Definition(reach.Mib, name);
            Func<SnmpVariableSample, string?> naming = at.Naming();
            ILookup<string?, SnmpVariableSample> walked = (await (chosen.Count > 0 ? at.Source.WalkAsync(chosen, cancellationToken) : at.Source.WalkAsync(definition, cancellationToken)).ToListAsync(cancellationToken).ConfigureAwait(false))
                .ToLookup(naming, StringComparer.OrdinalIgnoreCase);
            // As the scope holds its targets, not as they answered; one with no such table answered nothing, and is answered.
            Dictionary<string, int> place = new(StringComparer.OrdinalIgnoreCase);
            foreach (SnmpTarget target in at.Targets) place.TryAdd(target.Name, place.Count);
            foreach (IGrouping<string?, SnmpVariableSample> answered in walked.OrderBy(group => place.GetValueOrDefault(group.First().Target ?? string.Empty, int.MaxValue)).ThenBy(group => group.Key, StringComparer.Ordinal))
            {
                string target = answered.Key ?? string.Empty;
                if (answered.FirstOrDefault(sample => sample.Failure is not null) is { Failure: { } failure } failed)
                {
                    dark.Add(failure);
                    await _error.WriteLineAsync($"fathom: {target}: {reach.Explain(failure, failed.Target)}").ConfigureAwait(false);
                }
                else
                {
                    tables[target] = SnmpTable.Shape(reach.Mib, name, answered);
                }
            }
        }
        else
        {
            tables[at.Targets.Count > 0 ? at.Targets[0].Name : string.Empty] = chosen.Count == 0
                ? await at.Source.GetTableAsync(name, reach.Mib, cancellationToken).ConfigureAwait(false)
                : SnmpTable.Shape(reach.Mib, name, await at.Source.WalkAsync(chosen, cancellationToken).ToListAsync(cancellationToken).ConfigureAwait(false));
        }

        // The columns are the union of what the rows carry, since a sparse row is normal; a cell a row lacks is empty.
        string[] columns = [.. tables.Values.SelectMany(table => table).SelectMany(row => row.Keys).Distinct()];
        // Those asked for are in the order asked, after the INDEX objects a row says by its OID.
        if (chosen.Count > 0) columns = [.. columns.Except(chosen.Select(column => column.Name)), .. chosen.Select(column => column.Name)];
        await using CliRecordWriter output = CliRecordWriter.Create(Format(parse), _out, many ? ["target", "index", .. columns] : ["index", .. columns], textHeader: !many);
        foreach ((string target, SnmpTable table) in tables)
        {
            if (table.Count == 0) continue;
            if (many)
            {
                // Text keeps a table per target under its name; every other format carries the target as a column.
                await output.CommentAsync($"# {target}").ConfigureAwait(false);
                await output.CommentAsync(string.Join('\t', ["index", .. columns])).ConfigureAwait(false);
            }

            foreach (SnmpRow row in table)
            {
                string[] cells = [row.Index.ToString(), .. columns.Select(column => row.TryGetValue(column, out SnmpValue value) ? reach.Mib.Format(value, reach.Mib.Find(column)) : string.Empty)];
                await output.WriteAsync(many ? new CliRecord(string.Join('\t', cells), [target, .. cells]) : new CliRecord(null, cells)).ConfigureAwait(false);
            }
        }

        return CliExit.Of(many ? at.Targets.Count - dark.Count : tables.Count, dark);
    }, cancellationToken);

    // ── the write ──────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// <c>set</c>: object–value pairs, each value typed by the object's MIB -- an enumeration's label, an OID's
    /// name, text -- written in one PDU a device (RFC 3416 §4.2.5 makes it one transaction there). A scope is every device
    /// beneath it. Everything is checked before anything is asked; then it asks, or <c>--yes</c> does not, or
    /// <c>--what-if</c> says what it would do.
    /// </summary>
    internal Task<int> SetAsync(ParseResult parse, CancellationToken cancellationToken) => WithReachAsync(parse, async reach =>
    {
        string[] words = parse.GetRequiredValue(_syntax.Assignments);
        string address = parse.GetRequiredValue(_syntax.Target);
        CliValueType? said = parse.GetValue(_syntax.ValueType);
        if (words.Length % 2 != 0)
        {
            string hint = words.Any(IsTypeLetter) ? "; set takes <object> <value> pairs, the value typed by the MIB -- no type letters between them (--type says the type of an object no MIB defines)" : string.Empty;
            throw new FormatException($"'{words[^1]}' has no value to write{hint}; usage: fathom set <target> <object> <value> [<object> <value>]...");
        }

        List<(Varbind Write, MibNode? Definition)> writes = [];
        for (int i = 0; i < words.Length; i += 2)
        {
            Oid oid = reach.Mib.Instance(reach.Mib.Resolve(words[i])).Oid;        // a scalar's name writes its one instance
            MibNode? definition = reach.Mib.Find(oid);
            // The MIB types a value. Where no loaded MIB defines the object there is no type to go by, and guessing
            // one -- an OCTET STRING, as text is -- sends the agent a write it answers wrongType: so the command says
            // the type, or loads the MIB, and nothing is sent until it does.
            if (definition?.Syntax is null && said is null)
            {
                throw new FormatException(
                    $"no loaded MIB defines {words[i]}, so the type of '{words[i + 1]}' is not known: say it with --type "
                    + "(integer, unsigned, counter32, counter64, gauge, timeticks, string, hex, oid, ipaddress), or load the object's MIB with --mibs");
            }

            try
            {
                SnmpValue value = definition?.Syntax is null ? Typed(reach.Mib, words[i + 1], said!.Value) : reach.Mib.Parse(words[i + 1], definition);
                writes.Add((new Varbind(oid, value), definition));
            }
            catch (Exception wrong) when (wrong is FormatException or OverflowException or ArgumentException)
            {
                string hint = IsTypeLetter(words[i + 1]) ? "; set takes <object> <value> pairs, the value typed by the MIB -- no type letters between them (--type says the type of an object no MIB defines)" : string.Empty;
                throw new FormatException($"'{words[i + 1]}' cannot be written to {words[i]}: {wrong.Message}{hint}", wrong);
            }
        }

        await using CliSource at = await reach.AtAsync(address, cancellationToken).ConfigureAwait(false);
        // A write reaches what is beneath the word it was given (CONVENTIONS §1): a device, or every device of a scope.
        IReadOnlyList<SnmpTarget> targets = at.Targets;
        if (targets.Count == 0) throw new InvalidOperationException($"'{address}' has no devices in it, so there is nothing to write to");
        bool many = at.Source is IFathomScope and not IFathomTargetNode;
        Func<SnmpTarget, string> called = at.Calling();
        string[] written = [.. writes.Select(w => $"{reach.Mib.Describe(w.Write.Oid)} = {reach.Mib.Format(w.Write.Value, w.Definition)}")];

        if (parse.GetValue(_syntax.WhatIf))
        {
            foreach (SnmpTarget target in targets)
                foreach (string write in written) await _out.WriteLineAsync($"what if: set {write} on {called(target)}").ConfigureAwait(false);
            return CliExit.Done;
        }

        if (!parse.GetValue(_syntax.Yes))
        {
            // A write changes a production device, so it asks -- the module's High impact. A script cannot answer,
            // and is told how to say it meant it rather than left waiting on a prompt nobody sees.
            if (!_terminal.IsInteractive)
                throw new InvalidOperationException(
                    $"set changes {(many ? $"{Devices(targets.Count)}" : "the device")}, and there is no terminal to ask on: add --yes to write without asking, or --what-if to see what would be written");
            string write = string.Join(", ", written);
            targets = many ? await ChosenAsync(write, targets, called, cancellationToken).ConfigureAwait(false)
                : await ConfirmedAsync($"write {write} on {called(targets[0])}?", cancellationToken).ConfigureAwait(false) ? targets : [];
            if (targets.Count == 0)
            {
                await NoteAsync(parse, "nothing written").ConfigureAwait(false);
                return CliExit.Done;
            }
        }

        Varbind[] values = [.. writes.Select(w => w.Write)];
        await using CliRecordWriter output = Samples(parse);
        if (many) return await SetEachAsync(reach, at, output, targets, values, cancellationToken).ConfigureAwait(false);

        await using ISnmpChannel channel = at.Source as ISnmpChannel ?? reach.Fathom.Channels.Create(targets[0]);
        await foreach (SnmpVariableSample sample in channel.SetAsync(values, cancellationToken).ConfigureAwait(false))
            await output.WriteAsync(Record(reach, sample with { Target = sample.Target ?? targets[0].Name }, at.Named)).ConfigureAwait(false);
        return CliExit.Done;
    }, cancellationToken);

    private static string Devices(int count) => count == 1 ? "1 device" : $"{count} devices";

    /// <summary>
    /// A write over a scope: every device is tried, what each took is printed, each that did not is named on stderr with
    /// why, and the last line counts them. That count is said under <c>--quiet</c> too: it is a failure's line, not a note.
    /// </summary>
    private async Task<int> SetEachAsync(CliReach reach, CliSource at, CliRecordWriter output, IReadOnlyList<SnmpTarget> targets, Varbind[] values, CancellationToken cancellationToken)
    {
        Func<SnmpVariableSample, string?> naming = at.Naming();
        HashSet<string> took = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, Exception> failed = new(StringComparer.OrdinalIgnoreCase);
        // Only the devices that were said yes to: the scope narrowed to them is a scope, with the scope's own write.
        IFathomScope chosen = ((IFathomScope)at.Source).Where(new HashSet<SnmpTarget>(targets, ReferenceEqualityComparer.Instance).Contains);
        await foreach (SnmpVariableSample sample in chosen.SetAsync(values, cancellationToken).ConfigureAwait(false))
        {
            string name = naming(sample) ?? string.Empty;
            if (sample.Failure is { } failure)
            {
                if (!failed.TryAdd(name, failure)) continue;
                // No answer is not a refusal: the reply may be what was lost, so the device may hold the new value.
                string lost = failure is SnmpUnreachableException ? "; it may have taken the write all the same, so read it back" : string.Empty;
                await _error.WriteLineAsync($"fathom: {name}: {reach.Explain(failure, sample.Target)}{lost}").ConfigureAwait(false);
                continue;
            }

            took.Add(name);
            await output.WriteAsync(Record(reach, sample with { Target = name }, at.Named)).ConfigureAwait(false);
        }

        if (failed.Count > 0) await _error.WriteLineAsync($"fathom: {failed.Count} of {Devices(targets.Count)} did not take the write: {string.Join(", ", failed.Keys)}").ConfigureAwait(false);
        return CliExit.Of(took.Count, failed.Values);
    }

    /// <summary>
    /// The devices of a scope the operator says yes to, asked one at a time as <c>Set-SnmpValue</c> asks: <c>a</c> is this one
    /// and the rest, <c>q</c> none of the rest, and anything but a yes is a no. Nothing is written until every question is answered.
    /// </summary>
    private async Task<IReadOnlyList<SnmpTarget>> ChosenAsync(string write, IReadOnlyList<SnmpTarget> targets, Func<SnmpTarget, string> called, CancellationToken cancellationToken)
    {
        List<SnmpTarget> chosen = [];
        for (int i = 0; i < targets.Count; i++)
        {
            await _error.WriteAsync($"write {write} on {called(targets[i])} ({i + 1} of {targets.Count})? [y]es, [a]ll the rest, [N]o, [q]uit: ").ConfigureAwait(false);
            await _error.FlushAsync(cancellationToken).ConfigureAwait(false);
            switch ((await _terminal.AnswerAsync(cancellationToken).ConfigureAwait(false))?.Trim().ToUpperInvariant())
            {
                case "Y" or "YES":
                    chosen.Add(targets[i]);
                    break;
                case "A" or "ALL":
                    return [.. chosen, .. targets.Skip(i)];
                case null or "Q" or "QUIT":                                  // the end of input answers for no one
                    return chosen;
            }
        }

        return chosen;
    }

    // Net-SNMP's snmpset type letters, which a set does not take between an object and its value: named in the error when one turns up.
    private static bool IsTypeLetter(string word) => word is "=" or "i" or "u" or "s" or "x" or "d" or "n" or "o" or "t" or "a" or "c" or "g" or "b" or "U" or "I" or "F" or "D";

    /// <summary>A word as the value <c>--type</c> says it is.</summary>
    private static SnmpValue Typed(SnmpMib mib, string word, CliValueType type) => type switch
    {
        CliValueType.Integer => SnmpValue.From(word, SmiType.Integer),
        CliValueType.Unsigned or CliValueType.Gauge => SnmpValue.From(word, SmiType.Gauge32),
        CliValueType.Counter32 => SnmpValue.From(word, SmiType.Counter32),
        CliValueType.Counter64 => SnmpValue.From(word, SmiType.Counter64),
        CliValueType.TimeTicks => SnmpValue.From(word, SmiType.TimeTicks),
        CliValueType.Hex => SnmpValue.OctetString(Convert.FromHexString(word.Replace(":", string.Empty, StringComparison.Ordinal).Replace(" ", string.Empty, StringComparison.Ordinal))),
        CliValueType.Oid => SnmpValue.ObjectIdentifier(Oid.TryParse(word, out Oid dotted) ? dotted : mib.Resolve(word).Oid),
        CliValueType.IpAddress => SnmpValue.From(word, SmiType.IpAddress),
        _ => SnmpValue.From(word, SmiType.OctetString),
    };

    // ── is it there, and what is it ────────────────────────────────────────────────────────────────

    /// <summary>
    /// <c>probe</c>: a ping, then one read, of each target (<c>Test-SnmpTarget</c>). Every target is probed, and the
    /// code says whether all answered, none did, or some.
    /// </summary>
    internal Task<int> ProbeAsync(ParseResult parse, CancellationToken cancellationToken) => WithReachAsync(parse, async reach =>
    {
        List<SnmpTarget> targets = [];
        foreach (string word in parse.GetRequiredValue(_syntax.Targets))
        {
            await using CliSource at = await reach.AtAsync(word, cancellationToken).ConfigureAwait(false);
            targets.AddRange(at.Targets);
        }

        CliOutputFormat format = Format(parse);
        int answered = 0;
        await using (CliRecordWriter output = CliRecordWriter.Create(format is CliOutputFormat.Text ? CliOutputFormat.Table : format, _out,
            ["target", "endpoint", "reachable", "ping_ms", "answers", "round_trip_ms", "sys_name", "up_time", "error"]))
        {
            foreach (SnmpTarget target in targets)
            {
                SnmpTargetProbe probe = await SnmpProbe.ProbeAsync(target, reach.Fathom.Channels, cancellationToken: cancellationToken).ConfigureAwait(false);
                if (probe.Answers) answered++;
                await output.WriteAsync(Record(probe)).ConfigureAwait(false);
            }
        }

        // The probe's findings are the output, each target's own error in its row; the code is the summary.
        return answered == targets.Count ? CliExit.Done : answered == 0 ? CliExit.NoAnswer : CliExit.Partial;
    }, cancellationToken);

    /// <summary>
    /// A probe as a record. <c>reachable</c> is what an ICMP echo found, and where none could be sent from this host
    /// -- no permission, no ping -- it is unknown, never <c>false</c>: empty as text, <c>null</c> as JSON.
    /// </summary>
    internal static CliRecord Record(SnmpTargetProbe probe) => new(null,
        probe.Target, probe.EndPoint.ToString(), probe.Pinged ? probe.Reachable : null, probe.PingRoundTrip?.TotalMilliseconds, probe.Answers,
        probe.RoundTrip is { } roundTrip ? Math.Round(roundTrip.TotalMilliseconds, 1) : null, probe.SysName, probe.UpTime?.ToString(), probe.Error);

    /// <summary><c>describe</c>: what the MIB says of a node (<c>Get-SnmpMibNode</c>).</summary>
    internal Task<int> DescribeAsync(ParseResult parse, CancellationToken cancellationToken) => WithReachAsync(parse, async reach =>
    {
        string asked = parse.GetRequiredValue(_syntax.Name);
        // A name, an instance (sysName.0) or an OID: the node that defines it, or the nearest above an instance --
        // an instance is data, and what the MIB says of it is what it says of its object.
        MibNode node = reach.Mib.Find(asked) ?? reach.Mib.Find(reach.Mib.Resolve(asked).Oid)
            ?? throw reach.Mib.Unknown(asked);
        (string Column, string? Value)[] facts =
        [
            ("name", node.Name),
            ("oid", node.Oid.ToString()),
            ("module", node.Module),
            ("kind", node.Kind.ToString()),
            ("syntax", node.SyntaxName is { } named && node.Syntax is { } type && !string.Equals(named, type.ToString(), StringComparison.OrdinalIgnoreCase) ? $"{named} ({type})" : node.SyntaxName ?? node.Syntax?.ToString()),
            ("access", node.Access.ToString()),
            ("units", node.Units),
            ("enumeration", node.Enumeration.Count == 0 ? null : string.Join(", ", node.Enumeration.Select(n => $"{n.Name}({n.Value})"))),
            ("index", node.Index.Count == 0 ? null : string.Join(", ", node.Index.Select(i => i.Name))),
            ("description", node.Description is { } text ? string.Join(' ', text.Split((char[])['\n', '\r', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries)) : null),
        ];

        CliOutputFormat format = Format(parse);
        if (format is CliOutputFormat.Text)
        {
            // What a reader asked: the facts the node has, one a line, the empty ones left out.
            int width = facts.Max(fact => fact.Column.Length) + 1;
            foreach ((string column, string? value) in facts.Where(fact => !string.IsNullOrEmpty(fact.Value)))
                await _out.WriteLineAsync($"{(column + ":").PadRight(width)} {value}").ConfigureAwait(false);
            return CliExit.Done;
        }

        await using CliRecordWriter output = CliRecordWriter.Create(format, _out, [.. facts.Select(fact => fact.Column)]);
        await output.WriteAsync(new CliRecord(null, [.. facts.Select(fact => (object?)fact.Value)])).ConfigureAwait(false);
        return CliExit.Done;
    }, cancellationToken);

    /// <summary><c>resolve</c>: a name to its OID, an OID to its name (<c>Resolve-SnmpName</c>).</summary>
    internal Task<int> ResolveAsync(ParseResult parse, CancellationToken cancellationToken) => WithReachAsync(parse, async reach =>
    {
        string asked = parse.GetRequiredValue(_syntax.Name);
        (string name, string oid) = Oid.TryParse(asked, out Oid parsed)
            ? (reach.Mib.Describe(parsed), parsed.ToString())
            : (asked, reach.Mib.TryResolve(asked, out Oid resolved)
                ? resolved.ToString()
                // A name nothing defines is the caller's typo: the code that means "your command was wrong".
                : throw reach.Mib.Unknown(asked));

        await using CliRecordWriter output = CliRecordWriter.Create(Format(parse), _out, ["name", "oid"]);
        await output.WriteAsync(new CliRecord(Oid.TryParse(asked, out _) ? name : oid, name, oid)).ConfigureAwait(false);
        return CliExit.Done;
    }, cancellationToken);

    // ── the config's tree ────────────────────────────────────────────────────────────────────────

    /// <summary><c>identify</c>: ask every target of the scope what it is and implements.</summary>
    internal Task<int> IdentifyAsync(ParseResult parse, CancellationToken cancellationToken) => WithReachAsync(parse, async reach =>
    {
        string named = parse.GetValue(_syntax.Scope) ?? "*";
        await reach.DiscoverAsync(cancellationToken).ConfigureAwait(false);
        SnmpTarget[] targets = [.. reach.Named(named).Targets.Select(node => node.Target)];     // a typo is refused before anything is asked

        // Every target at once, each answering for itself, in the scope asked for and nowhere else.
        (SnmpTarget Target, SnmpDeviceIdentity? Who, SnmpHardware? Hardware, SnmpException? Failure)[] said = await Task.WhenAll(targets.Select(async target =>
        {
            ISnmpChannel channel = reach.Fathom.Channels.Create(target);
            await using (channel.ConfigureAwait(false))
            {
                try
                {
                    SnmpDeviceIdentity who = await channel.IdentifyAsync(reach.Mib, cancellationToken).ConfigureAwait(false);
                    return (target, who, await channel.HardwareAsync(cancellationToken).ConfigureAwait(false), (SnmpException?)null);
                }
                catch (SnmpException failure)
                {
                    return (target, (SnmpDeviceIdentity?)null, (SnmpHardware?)null, failure);
                }
            }
        })).ConfigureAwait(false);

        await using (CliRecordWriter output = CliRecordWriter.Create(Format(parse), _out, ["target", "answered", "vendor", "model", "version", "serial", "modules"]))
        {
            foreach ((SnmpTarget target, SnmpDeviceIdentity? who, SnmpHardware? hardware, SnmpException? failure) in said)
            {
                if (failure is not null) await _error.WriteLineAsync($"fathom: {target.Name}: {reach.Explain(failure, target.Name)}").ConfigureAwait(false);
                string? vendor = hardware?.Vendor ?? who?.Vendor, model = hardware?.Model ?? who?.Model;
                string modules = who is null ? string.Empty : string.Join(", ", who.Modules);
                await output.WriteAsync(new CliRecord(
                    who is null
                        ? $"{target.Name}\tdid not answer"
                        : string.Join('\t', target.Name, vendor ?? "-", model, hardware?.Version ?? "-", hardware?.Serial ?? "-", modules),
                    target.Name, who is not null, vendor, model, hardware?.Version, hardware?.Serial, who is null ? null : modules)).ConfigureAwait(false);
            }
        }

        // The code says whether every target answered, some or none, so a script that identifies before it acts can tell
        // that part of the scope is dark.
        return CliExit.Of(said.Count(one => one.Failure is null), [.. said.Select(one => one.Failure).OfType<Exception>()]);
    }, cancellationToken);

    /// <summary><c>neighbors</c>: who is on each port, read off the device itself, as <c>Get-SnmpNeighbor</c> reads them.</summary>
    internal Task<int> NeighborsAsync(ParseResult parse, CancellationToken cancellationToken) => WithReachAsync(parse, async reach =>
    {
        await using CliSource at = await reach.AtAsync(parse.GetRequiredValue(_syntax.Neighbor), cancellationToken).ConfigureAwait(false);
        await using CliRecordWriter output = CliRecordWriter.Create(Format(parse), _out, ["target", "port", "neighbor", "neighbor_port", "management_addresses", "source"]);
        bool many = at.Source is IFathomScope and not IFathomTargetNode;
        if (!many)
        {
            await WriteAsync(output, at.Targets.Count > 0 ? at.Targets[0].Name : string.Empty, await at.Source.NeighborsAsync(cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
            return CliExit.Done;
        }

        // A scope lists each of its targets' under its name. Every target is asked at once and each answers for
        // itself: one that does not is named with why, and the rest are still listed.
        (string Target, IReadOnlyList<SnmpNeighbor>? Neighbors, SnmpException? Failure)[] heard = await Task.WhenAll(((IFathomScope)at.Source).Targets.Select(async node =>
        {
            try
            {
                return (node.Target.Name, (IReadOnlyList<SnmpNeighbor>?)await node.NeighborsAsync(cancellationToken).ConfigureAwait(false), (SnmpException?)null);
            }
            catch (SnmpException failure)
            {
                return (node.Target.Name, null, failure);
            }
        })).ConfigureAwait(false);

        foreach ((string target, IReadOnlyList<SnmpNeighbor>? neighbors, SnmpException? failure) in heard)
        {
            if (failure is not null) await _error.WriteLineAsync($"fathom: {target}: {reach.Explain(failure, target)}").ConfigureAwait(false);
            if (neighbors is null) continue;
            await output.CommentAsync($"# {target}").ConfigureAwait(false);
            await WriteAsync(output, target, neighbors).ConfigureAwait(false);
        }

        return CliExit.Of(heard.Count(one => one.Failure is null), [.. heard.Select(one => one.Failure).OfType<Exception>()]);
    }, cancellationToken);

    private static async Task WriteAsync(CliRecordWriter output, string target, IReadOnlyList<SnmpNeighbor> neighbors)
    {
        foreach (SnmpNeighbor neighbor in neighbors)
        {
            string addresses = string.Join(", ", neighbor.ManagementAddresses.Select(a => a.ToString()));
            await output.WriteAsync(new CliRecord(
                $"{neighbor.Local}\t{neighbor.SystemName ?? neighbor.ChassisId}\t{neighbor.PortId}\t{addresses}",
                target, neighbor.Local, neighbor.SystemName ?? neighbor.ChassisId, neighbor.PortId, addresses, neighbor.Source)).ConfigureAwait(false);
        }
    }

    /// <summary><c>links</c>: the cables between the scope's targets.</summary>
    internal Task<int> LinksAsync(ParseResult parse, CancellationToken cancellationToken) => WithReachAsync(parse, async reach =>
    {
        IFathomScope at = reach.Named(parse.GetValue(_syntax.Scope) ?? "*");
        await using CliRecordWriter output = CliRecordWriter.Create(Format(parse), _out, ["a", "b"]);
        foreach (SnmpLink link in await at.LinksAsync(cancellationToken).ConfigureAwait(false))
            await output.WriteAsync(new CliRecord(null, link.A.ToString(), link.B.ToString())).ConfigureAwait(false);
        return CliExit.Done;
    }, cancellationToken);

    /// <summary><c>watch</c>: print every sample the config's variables pull, or one watch's, until Ctrl-C.</summary>
    internal Task<int> WatchAsync(ParseResult parse, CancellationToken cancellationToken)
        => parse.GetValue(_syntax.Watched) is { Length: > 0 } ? WatchTargetAsync(parse, cancellationToken) : WatchPlaneAsync(parse, cancellationToken);

    // What the config polls: its plane, or one of its watches.
    private Task<int> WatchPlaneAsync(ParseResult parse, CancellationToken cancellationToken) => WithReachAsync(parse, async reach =>
    {
        string? predicate = parse.GetValue(_syntax.Predicate);
        if (predicate is not null && reach.Holds(predicate))
            throw new ArgumentException($"watch: say what to read from {predicate}, as fathom watch {predicate} ifOperStatus --interval 5s");
        if (reach.Fathom.Plane is not { } plane) throw new InvalidOperationException("watch: the config pulls nothing; give an environment, scope or target Variables: (the objects to pull), or say what to read, fathom watch <target> <object>...");
        IAsyncEnumerable<SnmpVariableSample> watched = parse.GetValue(_syntax.WatchName) is { } name ? plane.Watch(name) : plane;   // an unknown name is refused before anything polls
        await reach.Fathom.StartAsync(cancellationToken).ConfigureAwait(false);
        // A failure is said on stderr already, by the poll's own log (1006).
        return await WatchedAsync(parse, reach, predicate is null ? watched : watched.Where(predicate), named: true, static _ => Task.CompletedTask, cancellationToken).ConfigureAwait(false);
    }, cancellationToken);

    // One target's objects, or every target's of a scope, at the interval the command line says; no config needed. A target
    // that stops answering is said once, and once more when it is back.
    private Task<int> WatchTargetAsync(ParseResult parse, CancellationToken cancellationToken) => WithReachAsync(parse, async reach =>
    {
        SnmpObjectReference[] objects = [.. parse.GetValue(_syntax.Watched)!.Select(name => reach.Mib.Resolve(name))];
        TimeSpan every = parse.GetValue(_syntax.Interval) ?? TimeSpan.FromSeconds(5);
        await using CliSource at = await reach.AtAsync(parse.GetValue(_syntax.Predicate)!, cancellationToken).ConfigureAwait(false);
        Func<SnmpVariableSample, string?> naming = at.Naming();
        HashSet<string> dark = new(StringComparer.OrdinalIgnoreCase);
        if (at.Source is not IFathomPollable tree)
            return await WatchedAsync(parse, reach, at.Source.Watch(objects, every, cancellationToken).Select(Named), at.Named, SaidAsync, cancellationToken).ConfigureAwait(false);

        // The command line's own poll, beside whatever the config's variables say, which nothing here starts.
        FathomMonitor monitor = tree.Watch(new FathomPollPlan(objects, every) { IntervalFixed = true });
        await using (((IAsyncDisposable)monitor).ConfigureAwait(false))
            return await WatchedAsync(parse, reach, monitor.Select(Named), at.Named, SaidAsync, cancellationToken).ConfigureAwait(false);

        SnmpVariableSample Named(SnmpVariableSample sample) => sample with { Target = naming(sample) };

        Task SaidAsync(SnmpVariableSample sample)
        {
            string target = sample.Target ?? string.Empty;
            if (sample.Failure is { } failure) return dark.Add(target) ? _error.WriteLineAsync($"fathom: {target}: {reach.Explain(failure, target)}") : Task.CompletedTask;
            return dark.Remove(target) ? NoteAsync(parse, $"{target} answers again") : Task.CompletedTask;
        }
    }, cancellationToken, settling: true);

    // A stream of samples, a record each as it arrives, until Ctrl-C or --first of them.
    private async Task<int> WatchedAsync(
        ParseResult parse, CliReach reach, IAsyncEnumerable<SnmpVariableSample> samples, bool named, Func<SnmpVariableSample, Task> saidAsync, CancellationToken cancellationToken)
    {
        int? first = parse.GetValue(_syntax.First);
        int written = 0;
        await using CliRecordWriter output = Samples(parse);
        try
        {
            await foreach (SnmpVariableSample sample in samples.WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                await saidAsync(sample).ConfigureAwait(false);
                if (sample.Failure is not null) continue;
                await output.WriteAsync(Record(reach, sample, named)).ConfigureAwait(false);
                await _out.FlushAsync(cancellationToken).ConfigureAwait(false);
                if (++written == first) break;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Ctrl-C: the watch ends, and that is the answer
        }

        return CliExit.Done;
    }

    /// <summary>
    /// <c>template</c>: a scope of the config exports what the config says of it -- hosts, groups, templates and
    /// triggers; a device exports what it implements, walked.
    /// </summary>
    internal Task<int> TemplateAsync(ParseResult parse, CancellationToken cancellationToken) => WithReachAsync(parse, async reach =>
    {
        string word = parse.GetValue(_syntax.TemplateTarget) ?? "*";
        string format = parse.GetValue(_syntax.Format) ?? "zabbix";
        string? template = parse.GetValue(_syntax.TemplateName);
        await using CliSource at = await reach.AtAsync(word, cancellationToken).ConfigureAwait(false);

        if (at.Source is IFathomScope scope)
        {
            ISnmpTemplateExporter planned = format == "prometheus"
                ? new PrometheusTemplateExporter(scope.Name)
                : new ZabbixTemplateExporter(template ?? "Fathom");
            await _out.WriteLineAsync(planned.Export(scope, reach.Fathom.Options, reach.Mib)).ConfigureAwait(false);
            return CliExit.Done;
        }

        // A Zabbix template is named after the target; a Prometheus module after --template-name, else the
        // device's own sysName -- never its address.
        SnmpObjectReference root = reach.Mib.Resolve(parse.GetValue(_syntax.TemplateSubtree) ?? "1.3.6.1.2.1");
        SnmpVariableSet walked = await at.Source.GetSubtreeAsync(root, reach.Mib, cancellationToken).ConfigureAwait(false);
        ISnmpTemplateExporter exporter = format == "prometheus"
            ? new PrometheusTemplateExporter(template ?? PrometheusTemplateExporter.ModuleName(walked))
            : new ZabbixTemplateExporter(template ?? word);
        await _out.WriteLineAsync(exporter.Export(walked, reach.Mib)).ConfigureAwait(false);
        return CliExit.Done;
    }, cancellationToken);

    /// <summary><c>help &lt;command&gt;</c>: that command's help, as <c>fathom &lt;command&gt; --help</c> prints it.</summary>
    internal async Task<int> HelpAsync(ParseResult parse, CancellationToken cancellationToken)
    {
        string[] topic = parse.GetValue(_syntax.HelpTopic) ?? [];
        ParseResult help = _syntax.Root.Parse([.. topic, "--help"], _syntax.Parser);
        if (topic.Length > 0 && help.CommandResult.Command == _syntax.Root)
            throw new ArgumentException($"'{string.Join(' ', topic)}' is not a command; fathom --help lists them");
        return await help.InvokeAsync(new InvocationConfiguration { Output = _out, Error = _error }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// <c>config show</c>: every key in force with the source that supplied it, or with <c>--target</c> one
    /// target's settled words with their origins (<c>Get-FathomConfig -Effective</c> / <c>-Target</c>). Secrets
    /// are the host's to withhold, and it does.
    /// </summary>
    internal Task<int> ConfigShowAsync(ParseResult parse, CancellationToken cancellationToken) => WithReachAsync(parse, async reach =>
    {
        if (parse.GetValue(_syntax.ShowTarget) is { } target)
        {
            // A name the config does not hold is a word of the command: the host says which names it has.
            await reach.DiscoverAsync(cancellationToken).ConfigureAwait(false);
            IReadOnlyList<FathomEffectiveSetting> settled = reach.Fathom.GetEffectiveSettings(target);
            await using CliRecordWriter settings = CliRecordWriter.Create(Format(parse), _out, ["setting", "value", "origin"]);
            foreach (FathomEffectiveSetting setting in settled)
                await settings.WriteAsync(new CliRecord($"{setting.Setting} = {setting.Value}  ({setting.Origin})", setting.Setting, setting.Value, setting.Origin)).ConfigureAwait(false);
            return CliExit.Done;
        }

        await using CliRecordWriter keys = CliRecordWriter.Create(Format(parse), _out, ["key", "value", "source"]);
        foreach (FathomEffectiveValue key in reach.Fathom.GetEffectiveConfig())
            await keys.WriteAsync(new CliRecord($"{key.Key} = {key.Value}  ({key.Source})", key.Key, key.Value, key.Source)).ConfigureAwait(false);
        return CliExit.Done;
    }, cancellationToken);

    /// <summary>
    /// <c>config validate</c>: the config composes, or it does not. Opening it is the whole check -- the binder and
    /// the validator run before the host exists -- so a refusal leaves as every refusal does, 2 with the validator's words.
    /// </summary>
    internal Task<int> ConfigValidateAsync(ParseResult parse, CancellationToken cancellationToken) => WithReachAsync(parse, async reach =>
    {
        int targets = reach.Fathom.Environments.Targets.Count;
        int environments = reach.Fathom.Options.Environments.Count;
        // What was not checked is said: a secret that is missing would stop the host this file is for.
        string secrets = reach.Fathom.Options.Secrets.Count == 0 ? string.Empty
            : parse.GetValue(_syntax.Resolve) ? "; every secret it refers to was read"
            : "; the secrets it refers to were not read (--resolve reads them)";
        string discovered = reach.Discovers ? "; what its Discover finds is not counted" : string.Empty;
        // A file is checked here for the host it is for, whose sink kinds this program need not have: each it could not
        // check is said on stderr and counted on the line, and does not fail the file.
        IReadOnlyList<string> unregistered = reach.Fathom.GetUnregisteredSinks();
        foreach (string sink in unregistered) await NoteAsync(parse, sink).ConfigureAwait(false);
        string sinks = unregistered.Count == 0 ? string.Empty : $"; {unregistered.Count} sink(s) only a host that registers their kind can run";
        await _out.WriteLineAsync($"{reach.Configuration}: valid -- {targets} target(s) in {environments} environment(s){discovered}{secrets}{sinks}").ConfigureAwait(false);
        return CliExit.Done;
    }, cancellationToken);

    // ── shared ─────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The config a command reads when <c>--config</c> names none: the environment's, else the per-user file's.</summary>
    internal string? DefaultConfiguration => CliReach.DefaultConfiguration(_environment, _userConfiguration);

    /// <summary>
    /// A command in its reach. A target's failure leaves here as its line and its code, because here is where the
    /// target is known -- its version, its user -- and so what its silence or its refusal may mean beyond the
    /// failure's own words.
    /// </summary>
    private async Task<int> WithReachAsync(ParseResult parse, Func<CliReach, Task<int>> verb, CancellationToken cancellationToken, bool settling = false)
    {
        // A command that tries a change on its own host has nothing to tell of the host's following it.
        CliLog log = Log(parse);
        await using CliReach reach = CliReach.Open(_syntax, parse, settling && !log.Verbose ? log with { Quiet = true } : log, _environment, AskSecret, Targets(cancellationToken));
        try
        {
            return await verb(reach).ConfigureAwait(false);
        }
        catch (SnmpException failure) when (failure is not SnmpUnknownObjectException)
        {
            return await FailedAsync(CliExit.Of(failure), reach.Explain(failure)).ConfigureAwait(false);
        }
    }

    private CliLog Log(ParseResult parse)
        => new(parse.GetValue(_syntax.Verbose), parse.GetValue(_syntax.Quiet), _terminal.ErrorIsTerminal && string.IsNullOrEmpty(_environment("NO_COLOR")), _error, _telemetry);

    /// <summary>Something fathom did that is not the command's output: said on stderr, unless <c>--quiet</c>.</summary>
    private Task NoteAsync(ParseResult parse, string message)
        => parse.GetValue(_syntax.Quiet) ? Task.CompletedTask : _error.WriteLineAsync($"fathom: {message}");

    private CliOutputFormat Format(ParseResult parse) => parse.GetValue(_syntax.Output);

    /// <summary>Ask the terminal a yes-or-no question, on stderr; anything but <c>y</c> or <c>yes</c> is no.</summary>
    private async Task<bool> ConfirmedAsync(string question, CancellationToken cancellationToken)
    {
        await _error.WriteAsync($"{question} [y/N] ").ConfigureAwait(false);
        await _error.FlushAsync(cancellationToken).ConfigureAwait(false);
        return (await _terminal.AnswerAsync(cancellationToken).ConfigureAwait(false))?.Trim().ToUpperInvariant() is "Y" or "YES";
    }

    /// <summary>Ask the terminal for a secret, the question on stderr; <see langword="null"/> when there is no one to ask.</summary>
    private Func<string, CancellationToken, Task<string?>>? AskSecret => _terminal.IsInteractive
        ? async (question, cancellationToken) =>
        {
            await _error.WriteAsync($"{question}: ").ConfigureAwait(false);
            await _error.FlushAsync(cancellationToken).ConfigureAwait(false);
            return await _terminal.SecretAsync(cancellationToken).ConfigureAwait(false);
        }
    : null;

    /// <summary>
    /// The targets standard input lists, for a command whose target is <c>-</c>: one a line, a blank line and a line
    /// that starts with <c>#</c> passed over, so a hosts file with comments is a list as it stands.
    /// </summary>
    private Func<IAsyncEnumerable<string>> Targets(CancellationToken cancellationToken) => () => ListedAsync(cancellationToken);

    private async IAsyncEnumerable<string> ListedAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        while (await _input.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            if (line.Trim() is { Length: > 0 } word && word[0] != '#') yield return word;
        }
    }

    private CliRecordWriter Samples(ParseResult parse) => CliRecordWriter.Create(Format(parse), _out, SampleColumns);

    /// <summary>
    /// A read's samples as records, and each target that could not be read named once on stderr with why: a scope's read
    /// goes on past a target that failed (PHILOSOPHY-APPLIED §7.3), so what answered is printed, a failure is never printed
    /// as a value, and the code says how much of the scope is dark -- all of it, or a corner.
    /// </summary>
    private async Task<int> WriteAsync(CliReach reach, CliSource at, CliRecordWriter output, IAsyncEnumerable<SnmpVariableSample> samples)
    {
        Dictionary<string, Exception> dark = new(StringComparer.OrdinalIgnoreCase);
        Func<SnmpVariableSample, string?> naming = at.Naming();
        await foreach (SnmpVariableSample sample in samples.ConfigureAwait(false))
        {
            if (sample.Failure is { } failure)
            {
                if (dark.TryAdd(naming(sample) ?? "", failure)) await _error.WriteLineAsync($"fathom: {naming(sample)}: {reach.Explain(failure, sample.Target)}").ConfigureAwait(false);
                continue;
            }

            await output.WriteAsync(Record(reach, sample with { Target = naming(sample) }, at.Named)).ConfigureAwait(false);
        }

        return CliExit.Of(at.Targets.Count - dark.Count, dark.Values);
    }

    /// <summary>
    /// A sample as a record: its text is <c>name = value</c>, the value rendered by its MIB (a PhysAddress by its
    /// DISPLAY-HINT, an enumeration by its label, an OID by its name), prefixed by the target when the config
    /// named it; its columns add the OID, the type, the raw value where the rendering is not it, and when it was read.
    /// </summary>
    private static CliRecord Record(CliReach reach, SnmpVariableSample sample, bool named)
    {
        string name = reach.Mib.Describe(sample.Object.Oid);
        string rendered = reach.Mib.Format(sample);
        string text = named ? $"{sample.Target}\t{name} = {rendered}" : $"{name} = {rendered}";
        // A number the MIB renders as that number is a number in every format that has them: JSON's 7854, never "7854".
        // Rendered otherwise -- a label, a duration, a hinted string -- the rendering is the value, and what the wire
        // carried is the raw.
        object? wire = sample.Value.Type switch
        {
            SmiType.Integer or SmiType.Counter32 or SmiType.Gauge32 or SmiType.TimeTicks => sample.Value.AsInt64(),
            SmiType.Counter64 => sample.Value.AsUInt64(),
            _ => null,
        };
        bool plain = wire is not null && string.Equals(Convert.ToString(wire, CultureInfo.InvariantCulture), rendered, StringComparison.Ordinal);
        object? raw = plain ? null : wire ?? (string.Equals(sample.Value.ToString(), rendered, StringComparison.Ordinal) ? null : sample.Value.ToString());
        return new CliRecord(text, sample.Target, name, sample.Object.Oid.ToString(), sample.Value.Type.ToString(), plain ? wire : rendered, raw, sample.At);
    }
}
