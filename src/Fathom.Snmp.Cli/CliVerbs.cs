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
    /// <c>get --next</c>'s answers. A GETNEXT is one PDU on the device's own channel: a name in the configuration reads
    /// that target's channel, a scope each of its targets'. It stays a loop over them because GETNEXT is a channel's verb
    /// and not a scope's (a scope answers GET, walks and queries), but it answers as the scope's own reads do: over a
    /// scope a target that does not answer is a failure in the stream, said and passed, so the command goes on to the
    /// rest and exits with the partial code as <c>get</c> does; a read of one target throws, as a read of one target does.
    /// </summary>
    private static async IAsyncEnumerable<SnmpVariableSample> NextAsync(
        CliReach reach, CliSource at, SnmpObjectReference[] objects, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        bool many = at.Source is IFathomScope and not IFathomTargetNode;
        foreach (SnmpTarget target in at.Targets)
        {
            List<SnmpVariableSample> answered;
            try
            {
                await using ISnmpChannel channel = at.Source as ISnmpChannel ?? reach.Context.Channels.Create(target);
                answered = await channel.GetNextAsync(objects, cancellationToken).ToListAsync(cancellationToken).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // over a scope whatever a target throws is its answer, said as samples; only the reader leaving ends the read
            catch (Exception failed) when (many && (failed is not OperationCanceledException || !cancellationToken.IsCancellationRequested))
#pragma warning restore CA1031
            {
                DateTimeOffset now = TimeProvider.System.GetUtcNow();
                answered = [.. objects.Select(@object => SnmpVariableSample.FromFailure(@object, failed, now))];
            }

            foreach (SnmpVariableSample sample in answered) yield return sample with { Target = sample.Target ?? target.Name };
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

        // A scope's table is its one walk, folded per target here rather than by the scope's own TableAsync: that
        // answers a dictionary which a target that failed is simply absent from, and the command has to say which
        // targets those were and why.
        var tables = new Dictionary<string, SnmpTable>(StringComparer.OrdinalIgnoreCase);
        var dark = new List<Exception>();
        if (many)
        {
            MibNode definition = SnmpTable.Definition(reach.Mib, name);
            ILookup<string?, SnmpVariableSample> walked = (await at.Source.WalkAsync(definition, cancellationToken).ToListAsync(cancellationToken).ConfigureAwait(false))
                .ToLookup(sample => sample.Target, StringComparer.OrdinalIgnoreCase);
            foreach (SnmpTarget target in at.Targets)
            {
                if (walked[target.Name].FirstOrDefault(sample => sample.Failure is not null)?.Failure is { } failure)
                {
                    dark.Add(failure);
                    await _error.WriteLineAsync($"fathom: {target.Name}: {reach.Explain(failure, target.Name)}").ConfigureAwait(false);
                }
                else
                {
                    tables[target.Name] = SnmpTable.Shape(reach.Mib, name, walked[target.Name]);
                }
            }
        }
        else
        {
            tables[at.Targets.Count > 0 ? at.Targets[0].Name : string.Empty] = await at.Source.TableAsync(name, reach.Mib, cancellationToken).ConfigureAwait(false);
        }

        // The columns are the union of what the rows carry, since a sparse row is normal; a cell a row lacks is empty.
        string[] columns = [.. tables.Values.SelectMany(table => table).SelectMany(row => row.Keys).Distinct()];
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

        return CliExit.Of(tables.Count, dark);
    }, cancellationToken);

    // ── the write ──────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// <c>set</c>: object–value pairs, each value typed by the object's MIB -- an enumeration's label, an OID's
    /// name, text -- written in one PDU (RFC 3416 §4.2.5 makes it one transaction). Everything is checked before
    /// anything is asked; then it asks, or <c>--yes</c> does not, or <c>--what-if</c> says what it would do.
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
        SnmpTarget target = at.Source switch
        {
            ISnmpChannel minted => minted.Target,
            IFathomTargetNode node => node.Target,
            _ => throw new InvalidOperationException($"'{address}' is a scope; set writes to one target"),
        };
        string[] written = [.. writes.Select(w => $"{reach.Mib.Describe(w.Write.Oid)} = {reach.Mib.Format(w.Write.Value, w.Definition)}")];

        if (parse.GetValue(_syntax.WhatIf))
        {
            foreach (string write in written) await _out.WriteLineAsync($"what if: set {write} on {target.Name}").ConfigureAwait(false);
            return CliExit.Done;
        }

        if (!parse.GetValue(_syntax.Yes))
        {
            // A write changes a production device, so it asks -- the module's High impact. A script cannot answer,
            // and is told how to say it meant it rather than left waiting on a prompt nobody sees.
            if (!_terminal.IsInteractive)
                throw new InvalidOperationException("set changes the device, and there is no terminal to ask on: add --yes to write without asking, or --what-if to see what would be written");
            if (!await ConfirmedAsync($"write {string.Join(", ", written)} on {target.Name}?", cancellationToken).ConfigureAwait(false))
            {
                await NoteAsync(parse, "nothing written").ConfigureAwait(false);
                return CliExit.Done;
            }
        }

        await using ISnmpChannel channel = at.Source as ISnmpChannel ?? reach.Context.Channels.Create(target);
        await using CliRecordWriter output = Samples(parse);
        await foreach (SnmpVariableSample sample in channel.SetAsync([.. writes.Select(w => w.Write)], cancellationToken).ConfigureAwait(false))
            await output.WriteAsync(Record(reach, sample with { Target = sample.Target ?? target.Name }, at.Named)).ConfigureAwait(false);
        return CliExit.Done;
    }, cancellationToken);

    // ── the notification ───────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// <c>trap</c>: a notification by its MIB name, sent to a manager -- port 162 unless the address says -- its varbinds
    /// object–value pairs typed by the MIB as a <c>set</c>'s are. <c>--inform</c> waits for the manager's acknowledgement,
    /// which the sender retransmits for as the target's retries say (RFC 3413 §3.3); none at all is no answer. Everything
    /// is checked before anything is sent.
    /// </summary>
    internal Task<int> TrapAsync(ParseResult parse, CancellationToken cancellationToken) => WithReachAsync(parse, async reach =>
    {
        string named = parse.GetRequiredValue(_syntax.Notification);
        string[] words = parse.GetValue(_syntax.Payload) ?? [];
        bool inform = parse.GetValue(_syntax.Inform);
        if (words.Length % 2 != 0)
            throw new FormatException($"'{words[^1]}' has no value to send; usage: fathom trap <manager> <notification> [<object> <value>]...");

        // The notification is a NOTIFICATION-TYPE: a name the MIB defines as anything else is the operator's slip, said as
        // such. An OID no loaded MIB defines is an enterprise's own notification, and goes as written.
        Oid identity = reach.Mib.Resolve(named).Oid;
        if (reach.Mib.Find(identity) is { } node && node.Oid == identity && node.Kind is not MibNodeKind.Notification)
            throw new FormatException($"{named} is a {node.Kind}, not a notification: name a NOTIFICATION-TYPE (linkDown, coldStart) or its OID");

        List<(Varbind Bound, MibNode? Definition)> payload = [];
        for (int i = 0; i < words.Length; i += 2)
        {
            Oid oid = reach.Mib.Instance(reach.Mib.Resolve(words[i])).Oid;          // a scalar's name is its one instance
            MibNode? definition = reach.Mib.Find(oid);
            if (definition?.Syntax is null)
                throw new FormatException($"no loaded MIB defines {words[i]}, so the type of '{words[i + 1]}' is not known: load the object's MIB with --mibs");
            try
            {
                payload.Add((new Varbind(oid, reach.Mib.Parse(words[i + 1], definition)), definition));
            }
            catch (Exception wrong) when (wrong is FormatException or OverflowException or ArgumentException)
            {
                throw new FormatException($"'{words[i + 1]}' cannot be sent as {words[i]}: {wrong.Message}", wrong);
            }
        }

        SnmpTarget manager = await reach.ManagerAsync(parse.GetRequiredValue(_syntax.Manager), cancellationToken).ConfigureAwait(false);
        try
        {
            SnmpNotifications.RequireSendable(manager.Version, inform ? PduType.InformRequest : PduType.TrapV2);
        }
        catch (NotSupportedException refused)
        {
            throw new FormatException(refused.Message, refused);
        }

        string kind = inform ? "inform" : "trap";
        string label = reach.Mib.Describe(identity);
        string where = SnmpAddress.Describe(manager.EndPoint);
        if (parse.GetValue(_syntax.WhatIf))
        {
            string carrying = payload.Count == 0 ? string.Empty
                : $" ({string.Join(", ", payload.Select(p => $"{reach.Mib.Describe(p.Bound.Oid)} = {reach.Mib.Format(p.Bound.Value, p.Definition)}"))})";
            await _out.WriteLineAsync($"what if: send {kind} {label}{carrying} to {where}").ConfigureAwait(false);
            return CliExit.Done;
        }

        ISnmpNotificationSender sender = reach.Context.Senders.Create(manager);
        SnmpNotificationBuilder notification = inform ? sender.Inform(identity) : sender.Trap(identity);
        if (parse.GetValue(_syntax.Uptime) is { } uptime) notification = notification.WithUptime(uptime);
        if (!await notification.Add(payload.Select(p => p.Bound)).SendAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new SnmpUnreachableException(
                $"'{where}' did not acknowledge the inform ({manager.Retries + 1} attempt(s) of {manager.Timeout.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture)}s)");
        }

        await NoteAsync(parse, inform ? $"inform {label} acknowledged by {where}" : $"trap {label} sent to {where}").ConfigureAwait(false);
        return CliExit.Done;
    }, cancellationToken);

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
                SnmpTargetProbe probe = await SnmpProbe.ProbeAsync(target, reach.Context.Channels, cancellationToken: cancellationToken).ConfigureAwait(false);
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

    // ── the configuration's tree ────────────────────────────────────────────────────────────────────────

    /// <summary><c>identify</c>: ask every target of the scope what it is and implements.</summary>
    internal Task<int> IdentifyAsync(ParseResult parse, CancellationToken cancellationToken) => WithReachAsync(parse, async reach =>
    {
        string scope = parse.GetValue(_syntax.Scope) ?? "*";
        _ = reach.Named(scope);                  // a typo is refused before anything is asked
        await reach.Context.Environments.IdentifyAsync(cancellationToken).ConfigureAwait(false);

        // The tree recomposes with the answers, so the targets are read again from the scope's name.
        List<string> dark = [];
        int asked = 0;
        await using (CliRecordWriter output = CliRecordWriter.Create(Format(parse), _out, ["target", "answered", "model", "vendor", "modules"]))
        {
            foreach (SnmpTarget target in reach.Named(scope).Targets.Select(node => node.Target))
            {
                asked++;
                SnmpDeviceIdentity? who = target.Identity;
                if (who is null) dark.Add(target.Name);
                await output.WriteAsync(new CliRecord(
                    who is null
                        ? $"{target.Name}\tdid not answer"
                        : $"{target.Name}\t{who.Model}{(who.Vendor is null ? "" : $" ({who.Vendor})")}\t{string.Join(", ", who.Modules)}",
                    target.Name, who is not null, who?.Model, who?.Vendor, who is null ? null : string.Join(", ", who.Modules))).ConfigureAwait(false);
            }
        }

        // Which ones did not answer, on stderr, and the code that says whether that was all of them or some, so a
        // script that identifies before it acts can tell that part of the scope is dark.
        if (dark.Count == 0) return CliExit.Done;
        return await FailedAsync(dark.Count == asked ? CliExit.NoAnswer : CliExit.Partial, $"{string.Join(", ", dark)} did not answer").ConfigureAwait(false);
    }, cancellationToken);

    /// <summary><c>neighbors</c>: who is on each port, read off the device itself, as <c>Get-SnmpNeighbor</c> reads them.</summary>
    internal Task<int> NeighborsAsync(ParseResult parse, CancellationToken cancellationToken) => WithReachAsync(parse, async reach =>
    {
        await using CliSource at = await reach.AtAsync(parse.GetRequiredValue(_syntax.Neighbor), cancellationToken).ConfigureAwait(false);
        await using CliRecordWriter output = CliRecordWriter.Create(Format(parse), _out, ["target", "port", "neighbor", "neighbor_port", "management_addresses"]);
        return await PerTargetAsync(reach, at, output, device => device.NeighborsAsync(cancellationToken), WriteAsync).ConfigureAwait(false);
    }, cancellationToken);

    /// <summary><c>routing</c>: who each router talks routing to, read off the router itself, as <c>Get-SnmpRoutingNeighbor</c> reads them.</summary>
    internal Task<int> RoutingAsync(ParseResult parse, CancellationToken cancellationToken) => WithReachAsync(parse, async reach =>
    {
        SnmpRoutingProtocol? protocol = parse.GetValue(_syntax.Protocol);
        await using CliSource at = await reach.AtAsync(parse.GetRequiredValue(_syntax.Neighbor), cancellationToken).ConfigureAwait(false);
        await using CliRecordWriter output = CliRecordWriter.Create(Format(parse), _out, ["target", "protocol", "neighbor", "address", "state", "up", "remote_as"]);
        return await PerTargetAsync(reach, at, output, device => device.RoutingNeighborsAsync(protocol, cancellationToken), WriteAsync).ConfigureAwait(false);
    }, cancellationToken);

    // One device's list, or a scope's, each target's under its name. Every target of a scope is asked at once and each
    // answers for itself: one that does not is named with why, and the rest are still listed.
    private async Task<int> PerTargetAsync<T>(CliReach reach, CliSource at, CliRecordWriter output, Func<ISnmpQueryable, ValueTask<IReadOnlyList<T>>> read, Func<CliRecordWriter, string, IReadOnlyList<T>, Task> write)
    {
        bool many = at.Source is IFathomScope and not IFathomTargetNode;
        if (!many)
        {
            await write(output, at.Targets.Count > 0 ? at.Targets[0].Name : string.Empty, await read(at.Source).ConfigureAwait(false)).ConfigureAwait(false);
            return CliExit.Done;
        }

        (string Target, IReadOnlyList<T>? Listed, SnmpException? Failure)[] heard = await Task.WhenAll(((IFathomScope)at.Source).Targets.Select(async node =>
        {
            try
            {
                return (node.Target.Name, (IReadOnlyList<T>?)await read(node).ConfigureAwait(false), (SnmpException?)null);
            }
            catch (SnmpException failure)
            {
                return (node.Target.Name, null, failure);
            }
        })).ConfigureAwait(false);

        foreach ((string target, IReadOnlyList<T>? listed, SnmpException? failure) in heard)
        {
            if (failure is not null) await _error.WriteLineAsync($"fathom: {target}: {reach.Explain(failure, target)}").ConfigureAwait(false);
            if (listed is null) continue;
            await output.CommentAsync($"# {target}").ConfigureAwait(false);
            await write(output, target, listed).ConfigureAwait(false);
        }

        return CliExit.Of(heard.Count(one => one.Failure is null), [.. heard.Select(one => one.Failure).OfType<Exception>()]);
    }

    private static async Task WriteAsync(CliRecordWriter output, string target, IReadOnlyList<SnmpRoutingNeighbor> neighbors)
    {
        foreach (SnmpRoutingNeighbor neighbor in neighbors)
        {
            string protocol = SnmpRouting.Word(neighbor.Protocol);
            string address = neighbor.Address?.ToString() ?? string.Empty;
            string remoteAs = neighbor.RemoteAs?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
            // The values as they are, for JSON: up a boolean, the AS a number, what a neighbour does not report null.
            await output.WriteAsync(new CliRecord(
                $"{protocol}\t{neighbor.RouterId ?? "-"}\t{(address.Length > 0 ? address : "-")}\t{neighbor.State}{(remoteAs.Length > 0 ? $"\tAS {remoteAs}" : "")}",
                target, protocol, neighbor.RouterId, neighbor.Address?.ToString(), neighbor.State, neighbor.Up, (long?)neighbor.RemoteAs)).ConfigureAwait(false);
        }
    }

    private static async Task WriteAsync(CliRecordWriter output, string target, IReadOnlyList<SnmpNeighbor> neighbors)
    {
        foreach (SnmpNeighbor neighbor in neighbors)
        {
            string addresses = string.Join(", ", neighbor.ManagementAddresses.Select(a => a.ToString()));
            await output.WriteAsync(new CliRecord(
                $"{neighbor.Local}\t{neighbor.SystemName ?? neighbor.ChassisId}\t{neighbor.PortId}\t{addresses}",
                target, neighbor.Local, neighbor.SystemName ?? neighbor.ChassisId, neighbor.PortId, addresses)).ConfigureAwait(false);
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

    /// <summary><c>watch</c>: run the configuration's watches and print every sample until Ctrl-C.</summary>
    internal Task<int> WatchAsync(ParseResult parse, CancellationToken cancellationToken) => WithReachAsync(parse, async reach =>
    {
        if (reach.Context.Plane is not { } plane) throw new InvalidOperationException("watch: the configuration declares no watches; add a Watches: section");
        await reach.Context.StartAsync(cancellationToken).ConfigureAwait(false);
        IAsyncEnumerable<SnmpVariableSample> samples = parse.GetValue(_syntax.Predicate) is { } predicate ? plane.Where(predicate) : plane;
        await using CliRecordWriter output = Samples(parse);
        try
        {
            await foreach (SnmpVariableSample sample in samples.WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                if (sample.Failure is not null) continue;                 // said on stderr already, by the poll's own log (1006)
                await output.WriteAsync(Record(reach, sample, named: true)).ConfigureAwait(false);
                await _out.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Ctrl-C: the watch ends, and that is the answer
        }

        return CliExit.Done;
    }, cancellationToken);

    /// <summary>
    /// <c>export</c>: a scope of the configuration exports what the configuration says of it -- hosts, groups, templates and
    /// triggers; a device exports what it implements, walked.
    /// </summary>
    internal Task<int> ExportAsync(ParseResult parse, CancellationToken cancellationToken) => WithReachAsync(parse, async reach =>
    {
        string word = parse.GetValue(_syntax.ExportTarget) ?? "*";
        string format = parse.GetValue(_syntax.Format) ?? "zabbix";
        string? template = parse.GetValue(_syntax.TemplateName);
        await using CliSource at = await reach.AtAsync(word, cancellationToken).ConfigureAwait(false);

        if (at.Source is IFathomScope scope)
        {
            ISnmpTemplateExporter planned = format == "prometheus"
                ? new PrometheusTemplateExporter(template ?? scope.Name)                   // --template-name names the module, as it does for a device
                : new ZabbixTemplateExporter(template ?? "Fathom");
            await _out.WriteLineAsync(planned.Export(scope, reach.Context.Options, reach.Mib)).ConfigureAwait(false);
            return CliExit.Done;
        }

        // A Zabbix template is named after the target; a Prometheus module after --template-name, else the
        // device's own sysName -- never its address.
        SnmpObjectReference root = reach.Mib.Resolve(parse.GetValue(_syntax.ExportSubtree) ?? "1.3.6.1.2.1");
        SnmpVariableSet walked = await at.Source.SnapshotAsync(root, reach.Mib, cancellationToken).ConfigureAwait(false);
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
    /// target's settled words with their origins (<c>Get-FathomConfiguration -Effective</c> / <c>-Target</c>). Secrets
    /// are the context's to withhold, and it does.
    /// </summary>
    internal Task<int> ConfigShowAsync(ParseResult parse, CancellationToken cancellationToken) => WithReachAsync(parse, async reach =>
    {
        if (parse.GetValue(_syntax.ShowTarget) is { } target)
        {
            // A name the configuration does not hold is a word of the command: the context says which names it has.
            IReadOnlyList<FathomEffectiveSetting> settled = reach.Context.GetEffectiveSettings(target);
            await using CliRecordWriter settings = CliRecordWriter.Create(Format(parse), _out, ["setting", "value", "origin"]);
            foreach (FathomEffectiveSetting setting in settled)
                await settings.WriteAsync(new CliRecord($"{setting.Setting} = {setting.Value}  ({setting.Origin})", setting.Setting, setting.Value, setting.Origin)).ConfigureAwait(false);
            return CliExit.Done;
        }

        await using CliRecordWriter keys = CliRecordWriter.Create(Format(parse), _out, ["key", "value", "source"]);
        foreach (FathomEffectiveValue key in reach.Context.GetEffectiveConfiguration())
            await keys.WriteAsync(new CliRecord($"{key.Key} = {key.Value}  ({key.Source})", key.Key, key.Value, key.Source)).ConfigureAwait(false);
        return CliExit.Done;
    }, cancellationToken);

    /// <summary>
    /// <c>config validate</c>: the configuration composes, or it does not. Opening it is the whole check -- the binder and
    /// the validator run before the context exists -- so a refusal leaves as every refusal does, 2 with the validator's words.
    /// </summary>
    internal Task<int> ConfigValidateAsync(ParseResult parse, CancellationToken cancellationToken) => WithReachAsync(parse, async reach =>
    {
        int targets = reach.Context.Environments.Targets.Count;
        int environments = reach.Context.Options.Environments.Count;
        await _out.WriteLineAsync($"{reach.Configuration}: valid -- {targets} target(s) in {environments} environment(s)").ConfigureAwait(false);
        return CliExit.Done;
    }, cancellationToken);

    // ── shared ─────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The configuration a command reads when <c>--config</c> names none: the environment's, else the per-user file's.</summary>
    internal string? DefaultConfiguration => CliReach.DefaultConfiguration(_environment, _userConfiguration);

    /// <summary>
    /// A command in its reach. A target's failure leaves here as its line and its code, because here is where the
    /// target is known -- its version, its user -- and so what its silence or its refusal may mean beyond the
    /// failure's own words.
    /// </summary>
    private async Task<int> WithReachAsync(ParseResult parse, Func<CliReach, Task<int>> verb, CancellationToken cancellationToken)
    {
        await using CliReach reach = CliReach.Open(_syntax, parse, Log(parse), _environment, AskSecret, Targets(cancellationToken));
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
        => new(parse.GetValue(_syntax.Verbose), parse.GetValue(_syntax.Quiet), _terminal.ErrorIsTerminal && string.IsNullOrEmpty(_environment("NO_COLOR")));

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
        await foreach (SnmpVariableSample sample in samples.ConfigureAwait(false))
        {
            if (sample.Failure is { } failure)
            {
                if (dark.TryAdd(sample.Target ?? "", failure)) await _error.WriteLineAsync($"fathom: {sample.Target}: {reach.Explain(failure, sample.Target)}").ConfigureAwait(false);
                continue;
            }

            await output.WriteAsync(Record(reach, sample, at.Named)).ConfigureAwait(false);
        }

        return CliExit.Of(at.Targets.Count - dark.Count, dark.Values);
    }

    /// <summary>
    /// A sample as a record: its text is <c>name = value</c> (a scalar by its bare name), the value rendered by its MIB (a PhysAddress by its
    /// DISPLAY-HINT, an enumeration by its label, an OID by its name), prefixed by the target when the configuration
    /// named it; its columns add the OID, the type, the raw value where the rendering is not it, and when it was read.
    /// </summary>
    private static CliRecord Record(CliReach reach, SnmpVariableSample sample, bool named)
    {
        string name = reach.Mib.Describe(sample.Object.Oid);
        string rendered = reach.Mib.Format(sample);
        // The text is for a person, so a scalar is named bare (sysName = core-1): its one instance, .0, says nothing, as the
        // shell's views name it. The object column -- JSON, CSV, the table -- keeps the instance, for whatever reads it.
        string shown = sample.Definition is { } scalar && scalar.IsScalarInstance(sample.Object.Oid) ? scalar.Name : name;
        string text = named ? $"{sample.Target}\t{shown} = {rendered}" : $"{shown} = {rendered}";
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
