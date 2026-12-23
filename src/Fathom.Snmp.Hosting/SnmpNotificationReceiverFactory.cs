// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Concurrent;
using System.Net;
using Fathom.Snmp;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Fathom;

/// <summary>
/// Opens the trap receivers a deployment declared, by name.
/// </summary>
/// <remarks>
/// Unlike a channel, a receiver <b>owns a bound socket</b>, so each name is opened once and cached — two
/// callers asking for <c>"public"</c> get the one listener on that port, because the alternative is a second
/// bind that fails or, worse, succeeds and splits the traps. That is the same line
/// <c>DefaultHttpClientFactory</c> draws between its pooled handlers and its minted clients, with the
/// receiver on the pooled side.
/// </remarks>
public interface ISnmpNotificationReceiverFactory : IAsyncDisposable
{
    /// <summary>The receiver a registered name describes, opening it on first use.</summary>
    /// <param name="name">The receiver's name.</param>
    ISnmpNotificationReceiver Create(string name);
}

internal sealed class SnmpNotificationReceiverFactory(
    IOptionsMonitor<FathomConfiguration> options,
    ISnmpCodec codec,
    ILoggerFactory? loggers = null,
    TimeProvider? time = null,
    IUsmUserStore? users = null,
    SnmpEngine? engine = null,
    FathomMetrics? metrics = null) : ISnmpNotificationReceiverFactory, IFathomFollowing
{
    // Each name's listener beside the words it was opened from: a name whose words change in place (a new Bind
    // written into the context in place) describes another socket, and is reopened on it.
    private readonly ConcurrentDictionary<string, (Words Words, UdpSnmpNotificationReceiver Receiver)> _open =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _opening = new();
    private bool _disposed;

    /// <summary>What a receiver was opened from, compared by value.</summary>
    private readonly record struct Words(string Bind, int? Buffer, System.Threading.Channels.BoundedChannelFullMode WhenFull, string? EngineId, string? EngineIdFile, uint? Enterprise)
    {
        public static Words Of(SnmpReceiverOptions receiver) => new(receiver.Bind, receiver.Buffer, receiver.WhenFull, receiver.EngineId, receiver.EngineIdFile, receiver.Enterprise);
    }

    public ISnmpNotificationReceiver Create(string name)
    {
        ArgumentNullException.ThrowIfNull(name);

        IDictionary<string, SnmpReceiverOptions> declared = options.CurrentValue.Receivers;

        if (!declared.TryGetValue(name, out SnmpReceiverOptions? receiver))
            throw new InvalidOperationException(
                declared.Count == 0
                    ? $"no notification receiver named '{name}' is registered; none are"
                    : $"no notification receiver named '{name}' is registered; the registered names are "
                      + string.Join(", ", declared.Keys.Order()));

        // The one open for these words, unless its reader closed it (`await using` on what this returns is how a
        // reader is written): a closed receiver is opened again, never handed out with its stream already ended.
        Words words = Words.Of(receiver);
        if (_open.TryGetValue(name, out var held) && held.Words == words && !held.Receiver.IsDisposed) return held.Receiver;

        lock (_opening)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);                                     // never a socket opened behind a closed container
            if (_open.TryGetValue(name, out held))
            {
                if (held.Words == words && !held.Receiver.IsDisposed) return held.Receiver;

                // The old socket is let go first: the new words may name the same port with other settings.
                // Its reader sees its stream end, which is what a receiver the configuration no longer describes does.
                held.Receiver.DisposeAsync().AsTask().GetAwaiter().GetResult();
                _open.TryRemove(name, out _);
            }

            UdpSnmpNotificationReceiver opened = Open(name, receiver);
            _open[name] = (words, opened);
            return opened;
        }
    }

    private UdpSnmpNotificationReceiver Open(string name, SnmpReceiverOptions receiver)
    {
        // Parsed here rather than through SnmpAddress.Parse, because port 0 means different things at the
        // two ends: for a TARGET it means "unspecified, use 162", since nobody addresses an agent on port
        // zero; for a BIND it means "any free port", which is exactly what an ephemeral listener asks for.
        // 162 is the RFC 3417 default when an operator wrote only an address.
        IPEndPoint bind = IPEndPoint.TryParse(receiver.Bind, out IPEndPoint? literal)
            ? (receiver.Bind.Contains(':', StringComparison.Ordinal) ? literal : new IPEndPoint(literal.Address, 162))
            : new IPEndPoint(SnmpAddress.ResolveHost(receiver.Bind), 162);

        // The engine as it opens, so a configured identity that cannot be kept is refused here; and with no user yet, asked for
        // again as v3 datagrams arrive, so the first user declared later is heard without closing the socket.
        UsmEngine? usm = Usm(name, receiver);
        return new UdpSnmpNotificationReceiver(
            () => usm ??= Usm(name, receiver),
            bind,
            codec,
            // The named factories rather than a mode argument, because the mode IS the policy's name and a
            // reader of the config should see which of the three a deployment chose.
            (receiver.Buffer, receiver.WhenFull) switch
            {
                (null, _) => FathomStreamPolicy.Wait(UdpSnmpNotificationReceiver.DefaultBuffer),
                ({ } capacity, System.Threading.Channels.BoundedChannelFullMode.DropOldest)
                    => FathomStreamPolicy.DropOldest(capacity),
                ({ } capacity, System.Threading.Channels.BoundedChannelFullMode.DropNewest or System.Threading.Channels.BoundedChannelFullMode.DropWrite)
                    => FathomStreamPolicy.DropNewest(capacity),
                ({ } capacity, _) => FathomStreamPolicy.Wait(capacity),
            },
            time,
            loggers?.CreateLogger("Fathom.Notifications"),
            metrics);
    }

    /// <summary>
    /// <b>The v3 half of a receiver</b>, under the users the host registered — the configuration's own security
    /// section, a directory, a keyring — exactly as an agent's is. No store, or an empty one, receives v1 and
    /// v2c only, until it has a user. Unlike an agent, a receiver with users but no configured identity still speaks v3: a trap
    /// needs no identity of the receiver's, and an inform is answered under one minted for the process.
    /// </summary>
    /// <remarks>
    /// An identity that outlives the process has a boots count that does too, as an agent's has: a configured
    /// <c>EngineId</c> keeps its count in the <c>EngineIdFile</c> beside it or in the engine's own state file,
    /// and an <c>EngineIdFile</c> alone keeps the ID it minted with the count. Only the identity minted for the
    /// process begins at one each time, and it is a new engine each time: nothing captured under the last
    /// one's keys authenticates under this one's.
    /// </remarks>
    private UsmEngine? Usm(string name, SnmpReceiverOptions receiver)
    {
        if (users is null || users.GetUsers().Count == 0) return null;

        SnmpEngineIdentity identity = receiver.EngineId is { Length: > 0 } engineId
            ? SnmpConfiguredEngine.Start($"Fathom:Receivers:{name}", engineId, receiver.EngineIdFile, time)
            : receiver.EngineIdFile is { Length: > 0 } file
                ? SnmpEngineIdentity.FromFile(file, receiver.Enterprise ?? DocumentationEnterprise, time)
                : engine?.Identity ?? SnmpEngineIdentity.Create(receiver.Enterprise ?? DocumentationEnterprise, time);   // the process's one engine ID (RFC 3411)
        return new UsmEngine(identity, users, timeProvider: time);
    }

    // The number the documentation's examples use; an organisation with its own says so in Enterprise.
    private const uint DocumentationEnterprise = 99999;

    /// <summary>
    /// <b>The receivers follow the configuration</b>, as the agents do: one declared now is open; one whose words changed
    /// is closed and opened again on them; one no longer declared is closed, and its readers see their stream end.
    /// What cannot be opened is logged (1509) and the rest still receive (design review DI-03).
    /// </summary>
    /// <param name="next">The configuration now in force.</param>
    public void Follow(FathomConfiguration next)
    {
        foreach ((string name, (Words words, UdpSnmpNotificationReceiver receiver)) in _open)
        {
            if (next.Receivers.TryGetValue(name, out SnmpReceiverOptions? declared) && Words.Of(declared) == words) continue;
            lock (_opening)
            {
                if (_open.TryGetValue(name, out var held) && ReferenceEquals(held.Receiver, receiver) && _open.TryRemove(name, out _))
                    receiver.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        }

        foreach (string name in next.Receivers.Keys)
        {
            try { Create(name); }
            catch (Exception refused) when (refused is InvalidOperationException or IOException or FormatException or System.Net.Sockets.SocketException or UnauthorizedAccessException)
            {
                loggers?.CreateLogger($"Fathom.Notifications.{name}").ReceiverNotOpened(refused, name, refused.Message);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        lock (_opening) _disposed = true;
        foreach ((_, ISnmpNotificationReceiver receiver) in _open.Values)
            await receiver.DisposeAsync().ConfigureAwait(false);

        _open.Clear();
    }
}
