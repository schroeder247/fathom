// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.CommandLine;
using System.Net.Sockets;
using Fathom.Snmp;

namespace Fathom.Cli;

/// <summary>
/// <b><c>fathom trap send</c> and <c>fathom trap listen</c>: notifications, sent and heard.</b> The sender is the host's own
/// (<see cref="ISnmpNotificationSenderFactory"/>), reached with the same words every read takes -- community, version,
/// v3 user -- and the receiver the host's too (<see cref="ISnmpNotificationReceiverFactory"/>): a config's
/// <c>Receivers:</c>, or the one <c>--listen</c> describes, which acknowledges each inform and speaks v3 for the users
/// the config's <c>Security:</c> declares. Net-SNMP's <c>snmptrap</c> and <c>snmptrapd</c>, in one tool.
/// </summary>
internal sealed partial class CliApp
{
    /// <summary>A notification's columns: what <c>traps</c> writes for each one heard.</summary>
    private static readonly string[] NotificationColumns = ["at", "source", "target", "version", "kind", "notification", "uptime", "payload"];

    /// <summary>
    /// <c>trap</c>: the notification by its MIB name, its payload as object-value pairs typed by the MIB, sent once -- or
    /// with <c>--inform</c> sent until acknowledged or the target's retries are spent, which is a failure naming the manager.
    /// A sent notification prints nothing, as any send does.
    /// </summary>
    internal Task<int> TrapSendAsync(ParseResult parse, CancellationToken cancellationToken) => WithReachAsync(parse, async reach =>
    {
        string[] words = parse.GetValue(_syntax.Payload) ?? [];
        string named = parse.GetRequiredValue(_syntax.Notification);
        CliValueType? said = parse.GetValue(_syntax.ValueType);
        if (words.Length % 2 != 0)
            throw new FormatException($"'{words[^1]}' has no value; usage: fathom trap send <manager> <notification> [<object> <value>]...");

        // Names and values before the manager: a typo is refused before anything is looked up or sent.
        Oid identity = Oid.TryParse(named, out Oid dotted) ? dotted : reach.Mib.Resolve(named).Oid;
        List<Varbind> payload = [];
        for (int i = 0; i < words.Length; i += 2)
        {
            Oid oid = reach.Mib.Instance(reach.Mib.Resolve(words[i])).Oid;
            MibNode? definition = reach.Mib.Find(oid);
            if (definition?.Syntax is null && said is null)
            {
                throw new FormatException(
                    $"no loaded MIB defines {words[i]}, so the type of '{words[i + 1]}' is not known: say it with --type "
                    + "(integer, unsigned, counter32, counter64, gauge, timeticks, string, hex, oid, ipaddress), or load the object's MIB with --mibs");
            }

            try
            {
                payload.Add(new Varbind(oid, definition?.Syntax is null ? Typed(reach.Mib, words[i + 1], said!.Value) : reach.Mib.Parse(words[i + 1], definition)));
            }
            catch (Exception wrong) when (wrong is FormatException or OverflowException or ArgumentException)
            {
                throw new FormatException($"'{words[i + 1]}' is not a value of {words[i]}: {wrong.Message}", wrong);
            }
        }

        (SnmpTarget manager, string? path) = await reach.ManagerAsync(parse.GetRequiredValue(_syntax.Manager), cancellationToken).ConfigureAwait(false);
        bool inform = parse.GetValue(_syntax.Inform);
        ISnmpNotificationSender sender = reach.Fathom.Senders.Create(manager, path);
        SnmpNotification notification = (inform ? sender.Inform(identity) : sender.Trap(identity)).Add(payload).Build();
        if (!await sender.SendAsync(notification, cancellationToken).ConfigureAwait(false))
        {
            return await FailedAsync(CliExit.NoAnswer,
                $"{manager.Name} did not acknowledge the inform within {manager.Retries + 1} attempt(s) of {manager.Timeout.TotalSeconds:0.###}s: "
                + "is a manager listening there (port 162 unless the address gives one), and does it take this community or user?").ConfigureAwait(false);
        }

        return CliExit.Done;
    }, cancellationToken);

    /// <summary>
    /// <c>traps</c>: every notification the receiver hears, a record each, written as it arrives -- until Ctrl-C, or until
    /// <c>--first</c> have. The receiver is the config's (the one it declares, or the one named), or the one
    /// <c>--listen</c> describes; with neither it listens where a manager does, on port 162 of every address.
    /// </summary>
    internal Task<int> TrapListenAsync(ParseResult parse, CancellationToken cancellationToken) => WithReachAsync(parse, async reach =>
    {
        ICollection<string> declared = reach.Fathom.Options.Receivers.Keys;
        string? named = parse.GetValue(_syntax.Receiver);
        string? listen = parse.GetValue(_syntax.TrapListen);
        string name = named ?? declared.Count switch
        {
            0 => "traps",
            1 => declared.Single(),
            _ => throw new ArgumentException($"the config declares {declared.Count} receivers ({string.Join(", ", declared.Order(StringComparer.OrdinalIgnoreCase))}): say which, fathom trap listen <receiver>"),
        };
        // The command line's address is the receiver's Bind, written into the host as any key is: the receiver it
        // opens is the config's with that one word changed, its buffer and v3 engine as declared.
        if (listen is not null) reach.Fathom.Set($"Receivers:{name}:Bind", listen);
        else if (named is null && declared.Count == 0) reach.Fathom.Set($"Receivers:{name}:Bind", $"0.0.0.0:{CliReach.NotificationPort}");

        ISnmpNotificationReceiver receiver;
        try
        {
            receiver = reach.Fathom.Receivers.Create(name);
        }
        catch (SocketException refused)
        {
            // The two an operator causes: a port another program (snmptrapd) holds, and port 162 without the privilege.
            return await FailedAsync(CliExit.Failed, $"cannot listen at {listen ?? reach.Fathom.Options.Receivers[name].Bind}: {CliExit.Describe(refused)} --listen says where (0.0.0.0:162 when omitted).").ConfigureAwait(false);
        }

        // A notification says the address it came from; a config knows which of its targets that is.
        await reach.DiscoverAsync(cancellationToken).ConfigureAwait(false);
        IReadOnlyDictionary<System.Net.IPAddress, SnmpTarget> senders = await reach.Fathom.Environments.ByAddressAsync(cancellationToken).ConfigureAwait(false);
        int? first = parse.GetValue(_syntax.First);
        int heard = 0;
        await NoteAsync(parse, $"receiving on {name} at {receiver.EndPoint} until {(first is { } n ? $"{n} notification(s) have arrived or " : string.Empty)}Ctrl-C").ConfigureAwait(false);
        await using CliRecordWriter output = CliRecordWriter.Create(Format(parse), _out, NotificationColumns);
        try
        {
            await foreach (SnmpNotification notification in receiver.WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                await output.WriteAsync(Record(reach.Mib, notification, notification.Source is { } from ? senders.GetValueOrDefault(from.Address)?.Name : null)).ConfigureAwait(false);
                await _out.FlushAsync(cancellationToken).ConfigureAwait(false);
                if (++heard == first) break;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Ctrl-C: listening ends, and that is the answer
        }

        if (receiver.DroppedCount > 0)
            await NoteAsync(parse, $"{name} dropped {receiver.DroppedCount:N0} notification(s) its buffer could not hold").ConfigureAwait(false);
        return CliExit.Done;
    }, cancellationToken);

    /// <summary>
    /// A notification as a record: its text is <c>source kind notification: payload</c>, each object and value named and
    /// rendered by the MIB; its columns add when it arrived, the version, and the sender's uptime. A community is a
    /// credential, and is never written.
    /// </summary>
    private static CliRecord Record(SnmpMib mib, SnmpNotification notification, string? sender)
    {
        string source = notification.Source?.ToString() ?? string.Empty;
        string from = sender is null ? source : $"{sender} ({source})";
        string kind = notification.IsInform ? "inform" : "trap";
        string identity = mib.Describe(notification.TrapOid);
        string payload = string.Join("; ", notification.Varbinds.Select(varbind => $"{mib.Describe(varbind.Oid)} = {mib.Format(varbind.Value, mib.Find(varbind.Oid))}"));
        string version = notification.Version switch
        {
            SnmpVersion.V1 => "1",
            SnmpVersion.V2c => "2c",
            SnmpVersion.V3 => "3",
            _ => string.Empty,
        };
        string text = payload.Length == 0 ? $"{from} {kind} {identity}" : $"{from} {kind} {identity}: {payload}";
        return new CliRecord(text, notification.ReceivedAt, source, sender, version, kind, identity, notification.Uptime, payload);
    }
}
