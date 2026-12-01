// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.CommandLine;
using Fathom.Snmp;

namespace Fathom.Cli;

/// <summary>The commands: each reads what its words denote and writes what came back as records.</summary>
internal sealed partial class CliApp
{
    /// <summary>A sample's columns: the record every read writes.</summary>
    private static readonly string[] SampleColumns = ["target", "object", "oid", "type", "value", "raw"];

    // ── reads ──────────────────────────────────────────────────────────────────────────────────────

    /// <summary><c>get</c>: the objects, in one GET -- or with <c>--next</c> each one's successor, in one GETNEXT.</summary>
    internal Task<int> GetAsync(ParseResult parse, CancellationToken cancellationToken) => WithReachAsync(parse, async reach =>
    {
        // Names before the device: a typo is refused before a name is looked up or a datagram sent.
        SnmpObjectReference[] objects = [.. parse.GetRequiredValue(_syntax.Objects).Select(name => reach.Mib.Resolve(name))];
        await using CliSource at = reach.At(parse.GetRequiredValue(_syntax.Target));
        await using CliRecordWriter output = Samples(parse);

        if (!parse.GetValue(_syntax.Next))
            return await WriteAsync(reach, output, at.Source.GetAsync(objects, cancellationToken)).ConfigureAwait(false);

        // A GETNEXT is one PDU on the device's own channel: a name in the configuration reads that target's channel,
        // a scope each of its targets'. It stays a loop over them because GETNEXT is a channel's verb and not a scope's --
        // a scope answers GET, walks and queries (ISnmpQueryable) -- so there is no read of the scope to hand it to, and a
        // target that does not answer ends it, as a read of one target does.
        foreach (SnmpTarget target in at.Targets)
        {
            await using ISnmpChannel channel = at.Source as ISnmpChannel ?? reach.Context.Channels.Create(target);
            await foreach (SnmpVariableSample sample in channel.GetNextAsync(objects, cancellationToken).ConfigureAwait(false))
                await output.WriteAsync(Record(reach, sample with { Target = sample.Target ?? target.Name })).ConfigureAwait(false);
        }

        return 0;
    }, cancellationToken);

    /// <summary><c>walk</c>: every object beneath the subtree; <c>--page-size</c> is each GETBULK's max-repetitions.</summary>
    internal Task<int> WalkAsync(ParseResult parse, CancellationToken cancellationToken) => WithReachAsync(parse, async reach =>
    {
        SnmpObjectReference root = reach.Mib.Resolve(parse.GetRequiredValue(_syntax.Subtree));
        int? pageSize = parse.GetValue(_syntax.PageSize);
        await using CliSource at = reach.At(parse.GetRequiredValue(_syntax.Target), pageSize);
        await using CliRecordWriter output = Samples(parse);

        // A page size given for a name in the configuration walks each of its targets on a channel minted with it -- the
        // tree's own channels walk at the target's own page size -- and those channels are a scope of their own, so the
        // walk is still a scope's: every target at once, a dark one named while the rest print (PHILOSOPHY-APPLIED §5.9ai).
        if (pageSize is { } repetitions && at.Source is IFathomScope named)
        {
            await using FathomScope paged = new(named.Name, [.. at.Targets.Select(target => new FathomTargetNode(target, reach.Context.Channels.Create(target with { MaxRepetitions = repetitions })))]);
            return await WriteAsync(reach, output, paged.WalkAsync(root, cancellationToken)).ConfigureAwait(false);
        }

        return await WriteAsync(reach, output, at.Source.WalkAsync(root, cancellationToken)).ConfigureAwait(false);
    }, cancellationToken);

    /// <summary><c>table</c>: a conceptual table, one record per row; a scope answers one table per target.</summary>
    internal Task<int> TableAsync(ParseResult parse, CancellationToken cancellationToken) => WithReachAsync(parse, async reach =>
    {
        string name = parse.GetRequiredValue(_syntax.Table);
        await using CliSource at = reach.At(parse.GetRequiredValue(_syntax.Target));

        IReadOnlyDictionary<string, SnmpTable> tables = at.Source is IFathomScope scope and not IFathomTargetNode
            ? await scope.TableAsync(name, reach.Mib, cancellationToken).ConfigureAwait(false)
            : new Dictionary<string, SnmpTable> { [(at.Targets.Count > 0 ? at.Targets[0].Name : string.Empty)] = await at.Source.TableAsync(name, reach.Mib, cancellationToken).ConfigureAwait(false) };

        // The columns are the union of what the rows carry, since a sparse row is normal; a cell a row lacks is empty.
        string[] columns = [.. tables.Values.SelectMany(table => table).SelectMany(row => row.Keys).Distinct()];
        bool many = tables.Count > 1 || at.Source is IFathomScope and not IFathomTargetNode;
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

        return 0;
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
        if (words.Length % 2 != 0)
        {
            string hint = words.Any(IsTypeLetter) ? "; set takes <object> <value> pairs, the value typed by the MIB -- no type letters" : string.Empty;
            throw new FormatException($"'{words[^1]}' has no value to write{hint}; usage: fathom set <target> <object> <value> [<object> <value>]...");
        }

        List<(Varbind Write, MibNode? Definition)> writes = [];
        for (int i = 0; i < words.Length; i += 2)
        {
            Oid oid = reach.Mib.Instance(reach.Mib.Resolve(words[i])).Oid;        // a scalar's name writes its one instance
            MibNode? definition = reach.Mib.Find(oid);
            try
            {
                writes.Add((new Varbind(oid, reach.Mib.Parse(words[i + 1], definition)), definition));
            }
            catch (Exception wrong) when (wrong is FormatException or OverflowException or ArgumentException)
            {
                string hint = IsTypeLetter(words[i + 1]) ? "; set takes <object> <value> pairs, the value typed by the MIB -- no type letters" : string.Empty;
                throw new FormatException($"'{words[i + 1]}' cannot be written to {words[i]}: {wrong.Message}{hint}", wrong);
            }
        }

        await using CliSource at = reach.At(address);
        SnmpTarget target = at.Source switch
        {
            ISnmpChannel minted => minted.Target,
            IFathomTargetNode node => node.Target,
            _ => throw new InvalidOperationException($"'{address}' is a scope; set writes to one target"),
        };
        string[] said = [.. writes.Select(w => $"{reach.Mib.Describe(w.Write.Oid)} = {reach.Mib.Format(w.Write.Value, w.Definition)}")];

        if (parse.GetValue(_syntax.WhatIf))
        {
            foreach (string write in said) await _out.WriteLineAsync($"what if: set {write} on {target.Name}").ConfigureAwait(false);
            return 0;
        }

        if (!parse.GetValue(_syntax.Yes))
        {
            // A write changes a production device, so it asks -- the module's High impact. A script cannot answer,
            // and is told how to say it meant it rather than left waiting on a prompt nobody sees.
            if (!_terminal.IsInteractive)
                throw new InvalidOperationException("set changes the device, and there is no terminal to ask on: add --yes to write without asking, or --what-if to see what would be written");
            await _error.WriteAsync($"write {string.Join(", ", said)} on {target.Name}? [y/N] ").ConfigureAwait(false);
            await _error.FlushAsync(cancellationToken).ConfigureAwait(false);
            if (_terminal.ReadLine!()?.Trim().ToUpperInvariant() is not ("Y" or "YES"))
            {
                await _error.WriteLineAsync("fathom: nothing written").ConfigureAwait(false);
                return 0;
            }
        }

        await using ISnmpChannel channel = at.Source as ISnmpChannel ?? reach.Context.Channels.Create(target);
        await using CliRecordWriter output = Samples(parse);
        await foreach (SnmpVariableSample sample in channel.SetAsync([.. writes.Select(w => w.Write)], cancellationToken).ConfigureAwait(false))
            await output.WriteAsync(Record(reach, sample with { Target = sample.Target ?? target.Name })).ConfigureAwait(false);
        return 0;
    }, cancellationToken);

    // Net-SNMP's snmpset type letters, which a set no longer takes: named in the error when one turns up.
    private static bool IsTypeLetter(string word) => word is "=" or "i" or "u" or "s" or "x" or "d" or "n" or "o" or "t" or "a" or "c" or "g" or "b" or "U" or "I" or "F" or "D";

    // ── is it there, and what is it ────────────────────────────────────────────────────────────────

    /// <summary>
    /// <c>probe</c>: a ping, then one read, of each target (<c>Test-SnmpTarget</c>). A target that did not answer
    /// is the device's fault, as for <c>get</c>: 1, and the rest are still probed.
    /// </summary>
    internal Task<int> ProbeAsync(ParseResult parse, CancellationToken cancellationToken) => WithReachAsync(parse, async reach =>
    {
        List<SnmpTarget> targets = [];
        foreach (string word in parse.GetRequiredValue(_syntax.Targets))
        {
            await using CliSource at = reach.At(word);
            targets.AddRange(at.Targets);
        }

        CliOutputFormat format = Format(parse);
        bool answered = true;
        await using (CliRecordWriter output = CliRecordWriter.Create(format is CliOutputFormat.Text ? CliOutputFormat.Table : format, _out,
            ["target", "endpoint", "reachable", "ping_ms", "answers", "round_trip_ms", "sys_name", "up_time", "error"]))
        {
            foreach (SnmpTarget target in targets)
            {
                SnmpTargetProbe probe = await SnmpProbe.ProbeAsync(target, reach.Context.Channels, cancellationToken: cancellationToken).ConfigureAwait(false);
                answered &= probe.Answers;
                await output.WriteAsync(new CliRecord(null,
                    probe.Target, probe.EndPoint.ToString(), probe.Reachable, probe.PingRoundTrip?.TotalMilliseconds, probe.Answers,
                    probe.RoundTrip is { } roundTrip ? Math.Round(roundTrip.TotalMilliseconds, 1) : null, probe.SysName, probe.UpTime?.ToString(), probe.Error)).ConfigureAwait(false);
            }
        }

        return answered ? 0 : 1;
    }, cancellationToken);

    /// <summary><c>describe</c>: what the MIB says of a node (<c>Get-SnmpMibNode</c>).</summary>
    internal Task<int> DescribeAsync(ParseResult parse, CancellationToken cancellationToken) => WithReachAsync(parse, async reach =>
    {
        string asked = parse.GetRequiredValue(_syntax.Name);
        // A name, an instance (sysName.0) or an OID: the node that defines it, or the nearest above an instance --
        // an instance is data, and what the MIB says of it is what it says of its object.
        MibNode node = reach.Mib.Find(asked) ?? reach.Mib.Find(reach.Mib.Resolve(asked).Oid)
            ?? throw new SnmpUnknownObjectException(asked);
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
            return 0;
        }

        await using CliRecordWriter output = CliRecordWriter.Create(format, _out, [.. facts.Select(fact => fact.Column)]);
        await output.WriteAsync(new CliRecord(null, [.. facts.Select(fact => (object?)fact.Value)])).ConfigureAwait(false);
        return 0;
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
                : throw new SnmpUnknownObjectException(asked));

        await using CliRecordWriter output = CliRecordWriter.Create(Format(parse), _out, ["name", "oid"]);
        await output.WriteAsync(new CliRecord(Oid.TryParse(asked, out _) ? name : oid, name, oid)).ConfigureAwait(false);
        return 0;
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
        await using (CliRecordWriter output = CliRecordWriter.Create(Format(parse), _out, ["target", "answered", "model", "vendor", "modules"]))
        {
            foreach (SnmpTarget target in reach.Named(scope).Targets.Select(node => node.Target))
            {
                SnmpDeviceIdentity? who = target.Identity;
                if (who is null) dark.Add(target.Name);
                await output.WriteAsync(new CliRecord(
                    who is null
                        ? $"{target.Name}\tdid not answer"
                        : $"{target.Name}\t{who.Model}{(who.Vendor is null ? "" : $" ({who.Vendor})")}\t{string.Join(", ", who.Modules)}",
                    target.Name, who is not null, who?.Model, who?.Vendor, who is null ? null : string.Join(", ", who.Modules))).ConfigureAwait(false);
            }
        }

        // A device that did not answer is the device's fault, as it is for get: 1, and which ones on stderr, so
        // a script that identifies before it acts can tell that part of the scope is dark.
        if (dark.Count == 0) return 0;
        await _error.WriteLineAsync($"fathom: {string.Join(", ", dark)} did not answer").ConfigureAwait(false);
        return 1;
    }, cancellationToken);

    /// <summary><c>neighbors</c>: who is on each port, read off the device itself, as <c>Get-SnmpNeighbor</c> reads them.</summary>
    internal Task<int> NeighborsAsync(ParseResult parse, CancellationToken cancellationToken) => WithReachAsync(parse, async reach =>
    {
        await using CliSource at = reach.At(parse.GetRequiredValue(_syntax.Neighbor));
        await using CliRecordWriter output = CliRecordWriter.Create(Format(parse), _out, ["target", "port", "neighbor", "neighbor_port", "management_addresses"]);

        // A scope lists each of its targets' under its name.
        IEnumerable<(string Target, IReadOnlyList<SnmpNeighbor> Neighbors)> heard = at.Source is IFathomScope scope and not IFathomTargetNode
            ? await Task.WhenAll(scope.Targets.Select(async node => (node.Target.Name, await node.NeighborsAsync(cancellationToken).ConfigureAwait(false)))).ConfigureAwait(false)
            : [((at.Targets.Count > 0 ? at.Targets[0].Name : string.Empty), await at.Source.NeighborsAsync(cancellationToken).ConfigureAwait(false))];
        bool many = at.Source is IFathomScope and not IFathomTargetNode;
        foreach ((string target, IReadOnlyList<SnmpNeighbor> neighbors) in heard)
        {
            if (many) await output.CommentAsync($"# {target}").ConfigureAwait(false);
            foreach (SnmpNeighbor neighbor in neighbors)
            {
                string addresses = string.Join(", ", neighbor.ManagementAddresses.Select(a => a.ToString()));
                await output.WriteAsync(new CliRecord(
                    $"{neighbor.Local}\t{neighbor.SystemName ?? neighbor.ChassisId}\t{neighbor.PortId}\t{addresses}",
                    target, neighbor.Local, neighbor.SystemName ?? neighbor.ChassisId, neighbor.PortId, addresses)).ConfigureAwait(false);
            }
        }

        return 0;
    }, cancellationToken);

    /// <summary><c>links</c>: the cables between the scope's targets.</summary>
    internal Task<int> LinksAsync(ParseResult parse, CancellationToken cancellationToken) => WithReachAsync(parse, async reach =>
    {
        IFathomScope at = reach.Named(parse.GetValue(_syntax.Scope) ?? "*");
        await using CliRecordWriter output = CliRecordWriter.Create(Format(parse), _out, ["a", "b"]);
        foreach (SnmpLink link in await at.LinksAsync(cancellationToken).ConfigureAwait(false))
            await output.WriteAsync(new CliRecord(null, link.A.ToString(), link.B.ToString())).ConfigureAwait(false);
        return 0;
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
                await output.WriteAsync(Record(reach, sample)).ConfigureAwait(false);
                await _out.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Ctrl-C: the watch ends, and that is the answer
        }

        return 0;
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
        await using CliSource at = reach.At(word);

        if (at.Source is IFathomScope scope)
        {
            ISnmpTemplateExporter planned = format == "prometheus"
                ? new PrometheusTemplateExporter(scope.Name)
                : new ZabbixTemplateExporter(template ?? "Fathom");
            await _out.WriteLineAsync(planned.Export(scope, reach.Context.Options, reach.Mib)).ConfigureAwait(false);
            return 0;
        }

        // A Zabbix template is named after the target; a Prometheus module after --template-name, else the
        // device's own sysName -- never its address.
        SnmpObjectReference root = reach.Mib.Resolve(parse.GetValue(_syntax.ExportSubtree) ?? "1.3.6.1.2.1");
        SnmpVariableSet walked = await at.Source.SnapshotAsync(root, reach.Mib, cancellationToken).ConfigureAwait(false);
        ISnmpTemplateExporter exporter = format == "prometheus"
            ? new PrometheusTemplateExporter(template ?? PrometheusTemplateExporter.ModuleName(walked))
            : new ZabbixTemplateExporter(template ?? word);
        await _out.WriteLineAsync(exporter.Export(walked, reach.Mib)).ConfigureAwait(false);
        return 0;
    }, cancellationToken);

    /// <summary><c>help &lt;command&gt;</c>: that command's help, as <c>fathom &lt;command&gt; --help</c> prints it.</summary>
    internal async Task<int> HelpAsync(ParseResult parse, CancellationToken cancellationToken)
    {
        string[] topic = parse.GetValue(_syntax.HelpTopic) ?? [];
        ParseResult help = _syntax.Root.Parse([.. topic, "--help"], _syntax.Parser);
        if (topic.Length > 0 && help.CommandResult.Command == _syntax.Root)
            throw new ArgumentException($"'{string.Join(' ', topic)}' is not a command; fathom --help lists them");
        return await help.InvokeAsync(new System.CommandLine.InvocationConfiguration { Output = _out, Error = _error }, cancellationToken).ConfigureAwait(false);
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
            await using CliRecordWriter settings = CliRecordWriter.Create(Format(parse), _out, ["setting", "value", "origin"]);
            foreach (FathomEffectiveSetting setting in reach.Context.GetEffectiveSettings(target))
                await settings.WriteAsync(new CliRecord($"{setting.Setting} = {setting.Value}  ({setting.Origin})", setting.Setting, setting.Value, setting.Origin)).ConfigureAwait(false);
            return 0;
        }

        await using CliRecordWriter keys = CliRecordWriter.Create(Format(parse), _out, ["key", "value", "source"]);
        foreach (FathomEffectiveValue key in reach.Context.GetEffectiveConfiguration())
            await keys.WriteAsync(new CliRecord($"{key.Key} = {key.Value}  ({key.Source})", key.Key, key.Value, key.Source)).ConfigureAwait(false);
        return 0;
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
        return 0;
    }, cancellationToken);

    // ── shared ─────────────────────────────────────────────────────────────────────────────────────

    private async Task<int> WithReachAsync(ParseResult parse, Func<CliReach, Task<int>> verb, CancellationToken cancellationToken)
    {
        await using CliReach reach = await CliReach.OpenAsync(_syntax, parse, _mib, _environment, AskSecret, cancellationToken).ConfigureAwait(false);
        return await verb(reach).ConfigureAwait(false);
    }

    private CliOutputFormat Format(ParseResult parse) => parse.GetValue(_syntax.Output);

    /// <summary>Ask the terminal for a secret, the question on stderr; <see langword="null"/> when there is no one to ask.</summary>
    private Func<string, string?>? AskSecret => _terminal.IsInteractive
        ? question =>
        {
            _error.Write($"{question}: ");
            _error.Flush();
            return _terminal.ReadSecret?.Invoke();
        }
    : null;

    private CliRecordWriter Samples(ParseResult parse) => CliRecordWriter.Create(Format(parse), _out, SampleColumns);

    /// <summary>
    /// A read's samples as records, and each device that could not be read named once on stderr with why: a scope's read
    /// goes on past a device that failed (PHILOSOPHY-APPLIED §7.3), so what answered is printed, a failure is never printed
    /// as a value, and the code is 1 -- the device's fault, as it is for <c>identify</c> -- so a script can tell part of
    /// the scope is dark.
    /// </summary>
    private async Task<int> WriteAsync(CliReach reach, CliRecordWriter output, IAsyncEnumerable<SnmpVariableSample> samples)
    {
        HashSet<string> dark = new(StringComparer.Ordinal);
        await foreach (SnmpVariableSample sample in samples.ConfigureAwait(false))
        {
            if (sample.Failure is { } failure)
            {
                if (dark.Add(sample.Target ?? "")) await _error.WriteLineAsync($"fathom: {sample.Target}: {failure.Message}").ConfigureAwait(false);
                continue;
            }

            await output.WriteAsync(Record(reach, sample)).ConfigureAwait(false);
        }

        return dark.Count == 0 ? 0 : 1;
    }

    /// <summary>
    /// A sample as a record: its text is <c>name = value</c>, the value rendered by its MIB (a PhysAddress by its
    /// DISPLAY-HINT, an enumeration by its label, an OID by its name), prefixed by the target when a configuration
    /// named it; its columns add the OID, the type and the raw value where the rendering is not it.
    /// </summary>
    private static CliRecord Record(CliReach reach, SnmpVariableSample sample)
    {
        string name = reach.Mib.Describe(sample.Object.Oid);
        string value = reach.Mib.Format(sample);
        string text = reach.Configuration is null ? $"{name} = {value}" : $"{sample.Target}\t{name} = {value}";
        return new CliRecord(text, sample.Target, name, sample.Object.Oid.ToString(), sample.Value.Type.ToString(), value, Raw(sample.Value, value));
    }

    /// <summary>
    /// The value as the wire carried it, where the MIB's rendering is not it: an enumeration's number, a
    /// TimeTicks count, a counter, the octets of a hinted string -- a number as a number. <see langword="null"/>
    /// where the rendering already is the value.
    /// </summary>
    private static object? Raw(SnmpValue value, string rendered)
    {
        object raw = value.Type switch
        {
            SmiType.Integer or SmiType.Counter32 or SmiType.Gauge32 or SmiType.TimeTicks => value.AsInt64(),
            SmiType.Counter64 => value.AsUInt64(),
            _ => value.ToString(),
        };
        return string.Equals(Convert.ToString(raw, System.Globalization.CultureInfo.InvariantCulture), rendered, StringComparison.Ordinal) ? null : raw;
    }
}
