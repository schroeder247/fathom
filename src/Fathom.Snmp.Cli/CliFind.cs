// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.CommandLine;
using System.Net;
using Fathom.Snmp;

namespace Fathom.Cli;

/// <summary><c>fathom find</c>: which switch and port a machine is on (<see cref="SnmpMachines"/>).</summary>
internal sealed partial class CliApp
{
    /// <summary><c>find</c>: the port a MAC or an IP address is behind, or every port on the way to it.</summary>
    internal Task<int> FindAsync(ParseResult parse, CancellationToken cancellationToken) => WithReachAsync(parse, async reach =>
    {
        string word = parse.GetRequiredValue(_syntax.Machine);
        IFathomScope at = reach.Named(parse.GetValue(_syntax.Scope) ?? "*");
        bool path = parse.GetValue(_syntax.Path);
        SnmpMachineSearch found = await at.LocateAsync(word, reach.Fathom.Channels, cancellationToken).ConfigureAwait(false);

        // Named before the answer: the machine may be behind a switch that could not say.
        foreach ((string target, SnmpException failure) in found.Failures.OrderBy(static one => one.Key, StringComparer.OrdinalIgnoreCase))
            await _error.WriteLineAsync($"fathom: {target}: {reach.Explain(failure, target)}").ConfigureAwait(false);

        CliOutputFormat format = Format(parse);
        if (found.Seen.Count > 0 || format is not CliOutputFormat.Text)
        {
            await using CliRecordWriter output = CliRecordWriter.Create(format is CliOutputFormat.Text ? CliOutputFormat.Table : format, _out,
                ["target", "port", "vlan", "mac", "address", "neighbor", "alias", .. path ? (string[])["here"] : []]);
            foreach (SnmpMachine seen in found.Seen.Where(seen => path || seen.IsHere))
                await output.WriteAsync(new CliRecord(null, [seen.Target, seen.Port, seen.Vlan, SnmpMachine.Written(seen.Mac), seen.Address?.ToString(), seen.Neighbor, seen.Alias, .. path ? (object?[])[seen.IsHere] : []])).ConfigureAwait(false);
        }

        if (found.Seen.Count > 0) return CliExit.Done;
        if (found.Failures.Count > 0 && found.Failures.Count == at.Targets.Count) return CliExit.NoAnswer;
        string why = found.Known.Count > 0 ? $"{string.Join(", ", found.Known.Select(static one => $"{one.Value} has '{SnmpMachine.Written(one.Key)}' for it"))}, but no switch here has that on a port"
            : SnmpMachines.TryParse(word, out _, out IPAddress? address) && address is not null ? "no device here has it in its ARP table; ask with the router it talks through in the scope, or look for its MAC address"
            : "no switch here has it on a port; one forgets a machine that has been silent for a few minutes";
        return await FailedAsync(CliExit.Failed, $"'{word}' was not found: {why}").ConfigureAwait(false);
    }, cancellationToken);
}
