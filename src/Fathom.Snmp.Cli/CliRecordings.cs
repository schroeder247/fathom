// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.CommandLine;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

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
        SnmpObjectReference root = reach.Mib.Resolve(parse.GetValue(_syntax.SnapshotSubtree) ?? "1.3.6.1");
        if (parse.GetValue(_syntax.SnapshotOut) is not { } path)
        {
            await using CliSource read = await reach.AtAsync(word, cancellationToken).ConfigureAwait(false);
            (await read.Source.SnapshotAsync(root, reach.Mib, cancellationToken).ConfigureAwait(false)).WriteSnmprec(_out);
            return CliExit.Done;
        }

        // The file is opened before the walk: a path that cannot be written is said at once, not after the minutes
        // a walk of a whole device takes. What it holds stays until there is a recording to put in its place, and a
        // file made here for a recording that never came is taken away again.
        bool existed = File.Exists(path);
        bool recorded = false;
        FileStream file;
        try
        {
            file = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read);
        }
        catch (DirectoryNotFoundException)
        {
            return await FailedAsync(CliExit.Usage, $"--out '{path}': its folder does not exist; make it first, or choose another path. Nothing was asked of {word}.").ConfigureAwait(false);
        }
        catch (UnauthorizedAccessException denied)
        {
            return await FailedAsync(CliExit.Failed, $"--out: {CliExit.Describe(denied)} Nothing was asked of {word}.").ConfigureAwait(false);
        }

        try
        {
            await using CliSource at = await reach.AtAsync(word, cancellationToken).ConfigureAwait(false);
            SnmpVariableSet answered = await at.Source.SnapshotAsync(root, reach.Mib, cancellationToken).ConfigureAwait(false);
            file.SetLength(0);
            await using (var writer = new StreamWriter(file, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), leaveOpen: true))
                answered.WriteSnmprec(writer);
            recorded = true;
            await NoteAsync(parse, $"{answered.Count} object(s) from {word} recorded in {Path.GetFullPath(path)}").ConfigureAwait(false);
            return CliExit.Done;
        }
        finally
        {
            await file.DisposeAsync().ConfigureAwait(false);
            if (!recorded && !existed) File.Delete(path);
        }
    }, cancellationToken);

    /// <summary><c>serve</c>: answer as the recording until Ctrl-C.</summary>
    internal async Task<int> ServeAsync(ParseResult parse, CancellationToken cancellationToken)
    {
        string path = parse.GetValue(_syntax.Recording)!;
        if (!File.Exists(path)) throw new FileNotFoundException($"Cannot find path '{Path.GetFullPath(path)}' because it does not exist.");
        if (!IPEndPoint.TryParse(parse.GetValue(_syntax.Listen)!, out IPEndPoint? listen))
            throw new FormatException($"--listen '{parse.GetValue(_syntax.Listen)}' is not address:port");

        SnmpVariableSet recorded = SnmpRecording.LoadSnmprec(path);
        if (parse.GetValue(_syntax.SubagentOf) is { } master) return await ServeIntoAsync(parse, recorded, path, master, cancellationToken).ConfigureAwait(false);

        string community = parse.GetValue(_syntax.ServeCommunity) ?? (_environment(CliReach.CommunityVariable) is { Length: > 0 } exported ? exported : "public");
        // The log every command has, so --verbose shows each request the agent answered or declined.
        ServiceCollection logging = [];
        CliReach.Logging(logging, Log(parse));
        await using ServiceProvider loggers = logging.BuildServiceProvider();
        ILoggerFactory? loggerFactory = loggers.GetService<ILoggerFactory>();
        ILogger? agentLog = loggerFactory?.CreateLogger($"Fathom.Agent.{Path.GetFileNameWithoutExtension(path)}");
        ISnmpAgent agent = new SnmpAgent(recorded, community);
        SnmpAgentXMaster? agentx = null;
        try
        {
            if (parse.GetResult(_syntax.AgentXMaster) is not null)
            {
                // A master answers in the recording's name: the community it answers decides who reaches the subagents' objects too.
                var options = new SnmpAgentXMasterOptions();
                if (parse.GetValue(_syntax.AgentXMaster) is { Length: > 0 } address) options.Listen.Add(address);
                agentx = new SnmpAgentXMaster(options, loggerFactory: loggerFactory);
                try
                {
                    await agentx.StartAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (Exception refused) when (refused is SocketException or IOException or FormatException or UnauthorizedAccessException)
                {
                    return await FailedAsync(CliExit.Failed, $"cannot be an AgentX master at {parse.GetValue(_syntax.AgentXMaster) ?? "the default address"}: {refused.Message}").ConfigureAwait(false);
                }
                agent = agentx.Extend(agent);
            }

            ISnmpListener served;
            try
            {
                served = agent.Serve(listen, logger: agentLog);
            }
            catch (SocketException refused)
            {
                // The two an operator causes: a port another program holds, and a port below 1024 without the privilege.
                return await FailedAsync(CliExit.Failed, $"cannot answer at {listen}: {CliExit.Describe(refused)} --listen says where (127.0.0.1:1161 when omitted).").ConfigureAwait(false);
            }

            await using (served.ConfigureAwait(false))
            {
                // The community is a credential, even a lab's: said by where it came from, never echoed.
                await NoteAsync(parse, $"serving {recorded.Count} object(s) from {Path.GetFileName(path)} at {served.EndPoint} until Ctrl-C").ConfigureAwait(false);
                if (agentx is not null)
                    await NoteAsync(parse, $"AgentX master at {string.Join(", ", agentx.Endpoints.Select(AgentXAddress))}: subagents' subtrees join the recording's").ConfigureAwait(false);
                await UntilCancelledAsync(cancellationToken).ConfigureAwait(false);
            }
            return CliExit.Done;
        }
        finally
        {
            // Every subagent is told the master is going (reasonShutdown) before the socket closes.
            if (agentx is not null) await agentx.StopAsync(CancellationToken.None).ConfigureAwait(false);
            agentx?.Dispose();
        }
    }

    /// <summary>
    /// <c>serve --subagent-of</c>: the recording as subtrees of another master's agent -- snmpd's -- until Ctrl-C. It
    /// registers when the master is there and again whenever the master restarts; the master's access control decides who
    /// reaches it.
    /// </summary>
    private async Task<int> ServeIntoAsync(ParseResult parse, SnmpVariableSet recorded, string path, string master, CancellationToken cancellationToken)
    {
        string[] subtrees = parse.GetValue(_syntax.SubagentSubtree) ?? [];
        if (subtrees.Length == 0)
            return await FailedAsync(CliExit.Usage, "--subagent-of serves into a master's tree, so it needs the subtrees it answers for: --subtree 1.3.6.1.4.1.99999 (repeat for more)").ConfigureAwait(false);

        var options = new SnmpAgentXSubagentOptions { Master = master, Description = $"fathom serve {Path.GetFileName(path)}" };
        foreach (string subtree in subtrees) options.Subtrees.Add(subtree);
        SnmpAgentXSubagent? subagent = null;
        try
        {
            try
            {
                subagent = new SnmpAgentXSubagent("serve", new SnmpAgent(recorded), options);
            }
            catch (Exception refused) when (refused is ArgumentException or FormatException)
            {
                return await FailedAsync(CliExit.Usage, refused.Message).ConfigureAwait(false);
            }

            await subagent.StartAsync(cancellationToken).ConfigureAwait(false);
            await NoteAsync(parse, $"serving {recorded.Count} object(s) from {Path.GetFileName(path)} into the AgentX master at {master} until Ctrl-C").ConfigureAwait(false);
            await SayRegisteredAsync(parse, subagent, master, subtrees.Length, cancellationToken).ConfigureAwait(false);
            await UntilCancelledAsync(cancellationToken).ConfigureAwait(false);
            await subagent.StopAsync(CancellationToken.None).ConfigureAwait(false);
            return CliExit.Done;
        }
        finally
        {
            subagent?.Dispose();
        }
    }

    // What the master accepted, once it has -- or that it is not there yet, while the subagent keeps trying.
    private async Task SayRegisteredAsync(ParseResult parse, SnmpAgentXSubagent subagent, string master, int subtrees, CancellationToken cancellationToken)
    {
        using var asking = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        asking.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            while (subagent.SessionId is null) await Task.Delay(TimeSpan.FromMilliseconds(50), TimeProvider.System, asking.Token).ConfigureAwait(false);
            await NoteAsync(parse, $"session {subagent.SessionId}: the master registered {subagent.Registered.Count} of {subtrees} subtree(s)").ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            await NoteAsync(parse, $"no AgentX master answers at {master} yet; trying again until it does").ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Ctrl-C before the master answered.
        }
    }

    private static async Task UntilCancelledAsync(CancellationToken cancellationToken)
    {
        try { await Task.Delay(Timeout.InfiniteTimeSpan, TimeProvider.System, cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { /* Ctrl-C: the agent stops, and that is the answer */ }
    }

    // An endpoint in the words --agentx-master and snmpd.conf's agentXSocket take.
    private static string AgentXAddress(EndPoint endpoint) => endpoint switch
    {
        UnixDomainSocketEndPoint unix => $"unix:{unix}",
        IPEndPoint { AddressFamily: AddressFamily.InterNetworkV6 } ip => $"tcp:[{ip.Address}]:{ip.Port}",
        IPEndPoint ip => $"tcp:{ip.Address}:{ip.Port}",
        _ => endpoint.ToString() ?? string.Empty,
    };
}
