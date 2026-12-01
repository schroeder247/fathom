// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.CommandLine;
using System.Net;

namespace Fathom.Cli;

/// <summary>
/// <b><c>fathom snapshot</c> and <c>fathom serve</c>: a device recorded, and played back.</b> The walk is the SDK's
/// snapshot, the file snmpsim's <c>.snmprec</c> (<see cref="SnmpRecording"/>), and the agent the SDK's own
/// (<see cref="SnmpServe"/>) -- so any real device becomes a fixture a test or a demo can talk to.
/// </summary>
internal sealed partial class CliApp
{
    /// <summary><c>snapshot</c>: walk a device and write what it answered.</summary>
    internal Task<int> SnapshotAsync(ParseResult parse, CancellationToken cancellationToken) => WithReachAsync(parse, async reach =>
    {
        string word = parse.GetValue(_syntax.Target)!;
        await using CliSource at = reach.At(word);
        SnmpObjectReference root = reach.Mib.Resolve(parse.GetValue(_syntax.SnapshotSubtree) ?? "1.3.6.1");
        SnmpVariableSet recorded = await at.Source.SnapshotAsync(root, reach.Mib, cancellationToken).ConfigureAwait(false);

        if (parse.GetValue(_syntax.SnapshotOut) is { } path)
        {
            recorded.SaveSnmprec(path);
            await _error.WriteLineAsync($"fathom: {recorded.Count} object(s) from {word} recorded in {Path.GetFullPath(path)}").ConfigureAwait(false);
        }
        else
        {
            recorded.WriteSnmprec(_out);
        }

        return 0;
    }, cancellationToken);

    /// <summary><c>serve</c>: answer as the recording until Ctrl-C.</summary>
    internal async Task<int> ServeAsync(ParseResult parse, CancellationToken cancellationToken)
    {
        string path = parse.GetValue(_syntax.Recording)!;
        if (!File.Exists(path)) throw new FileNotFoundException($"Cannot find path '{Path.GetFullPath(path)}' because it does not exist.");
        if (!IPEndPoint.TryParse(parse.GetValue(_syntax.Listen)!, out IPEndPoint? listen))
            throw new FormatException($"--listen '{parse.GetValue(_syntax.Listen)}' is not address:port");

        SnmpVariableSet recorded = SnmpRecording.LoadSnmprec(path, _mib);
        string community = parse.GetValue(_syntax.ServeCommunity)!;
        await using ISnmpListener served = recorded.Serve(listen, community);
        await _error.WriteLineAsync($"fathom: serving {recorded.Count} object(s) from {Path.GetFileName(path)} at {served.EndPoint} (community {community}); Ctrl-C stops").ConfigureAwait(false);
        try { await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException) { /* Ctrl-C: the agent stops, and that is the answer */ }
        return 0;
    }
}
