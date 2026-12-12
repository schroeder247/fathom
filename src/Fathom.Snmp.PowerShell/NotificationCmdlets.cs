// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using Fathom.Snmp;

namespace Fathom.PowerShell;

/// <summary>
/// Send a trap, or with <c>-Inform</c> an inform, to a manager: the notification by its MIB name, its varbinds typed by
/// the MIB as <c>Set-SnmpValue</c> types a value.
/// </summary>
/// <remarks>
/// <para>
/// The manager is any <c>-Target</c> a device cmdlet takes; an address without a port is UDP 162, where managers listen
/// (RFC 3417 §3). The notification is its <c>snmpTrapOID.0</c>: a NOTIFICATION-TYPE's name (<c>linkDown</c>), or the OID
/// of one no loaded MIB defines. <c>sysUpTime.0</c> is how long this session has been up unless <c>-Uptime</c> says.
/// </para>
/// <para>
/// A trap is sent and not answered. An inform is acknowledged, and retransmitted, the same request again, as
/// <c>-Retries</c> says (RFC 3413 §3.3); one nobody acknowledges is a non-terminating error, <c>SnmpNoAnswer</c>, as a
/// device that does not answer is. It writes nothing when it succeeds.
/// </para>
/// </remarks>
[Cmdlet(VerbsCommunications.Send, "SnmpTrap", SupportsShouldProcess = true, ConfirmImpact = ConfirmImpact.Low)]
public sealed class SendSnmpTrapCommand : SnmpCmdletBase
{
    /// <summary>The notification: a NOTIFICATION-TYPE's name (<c>linkDown</c>, <c>coldStart</c>), or a dotted OID.</summary>
    [Parameter(Mandatory = true, Position = 1)]
    [ArgumentCompleter(typeof(MibNameCompleter))]
    public string Notification { get; set; } = string.Empty;

    /// <summary>
    /// Its varbinds: object names (<c>ifIndex.2</c>) and their values, typed by the MIB as <c>Set-SnmpValue</c> types one.
    /// <c>[ordered]@{}</c> keeps their order; a value that is already an <c>SnmpValue</c> goes as it is.
    /// </summary>
    [Parameter]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2227:Collection properties should be read only", Justification = "a cmdlet parameter: the shell binds a hashtable to it")]
    public System.Collections.IDictionary? Varbind { get; set; }

    /// <summary>The sender's <c>sysUpTime.0</c> it carries (<c>42s</c>, <c>3d</c>); how long this session has been up when not given.</summary>
    [Parameter]
    [IntervalTransformation]
    public TimeSpan? Uptime { get; set; }

    /// <summary>Send an inform, which the manager acknowledges, in place of a trap, which it does not.</summary>
    [Parameter]
    public SwitchParameter Inform { get; set; }

    private protected override int AddressPort => SnmpAddress.NotificationPort;

    // A name the context declares is sent to as a manager: on 162 unless its address says a port.
    private protected override SnmpTarget Declared(IFathomTargetNode node) => SnmpNotifications.Manager(node);

    /// <inheritdoc/>
    protected override void ProcessTarget()
    {
        if (Uptime is { } asked && (asked < TimeSpan.Zero || asked > SnmpNotifications.LongestUptime))
        {
            ThrowTerminatingError(new ErrorRecord(
                new PSArgumentException($"-Uptime is at most {SnmpNotifications.LongestUptime} (TimeTicks counts 2^32 hundredths of a second) and not negative, not {asked}; a longer one would arrive wrapped"),
                "UptimeOutOfRange", ErrorCategory.InvalidArgument, asked));
            return;
        }

        Oid identity = Mib.Resolve(Notification).Oid;
        if (Mib.Find(identity) is { } node && node.Oid == identity && node.Kind is not MibNodeKind.Notification)
        {
            ThrowTerminatingError(new ErrorRecord(
                new PSArgumentException($"{Notification} is a {node.Kind}, not a notification: name a NOTIFICATION-TYPE (linkDown, coldStart) or its OID"),
                "NotANotification", ErrorCategory.InvalidArgument, Notification));
            return;
        }

        List<global::Fathom.Snmp.Varbind> payload = Payload();
        SnmpTarget manager = Device;
        PduType kind = Inform ? PduType.InformRequest : PduType.TrapV2;
        try
        {
            SnmpNotifications.RequireSendable(manager.Version, kind);
        }
        catch (NotSupportedException refused)
        {
            ThrowTerminatingError(new ErrorRecord(new PSArgumentException(refused.Message, refused), "InformNeedsV2c", ErrorCategory.InvalidArgument, manager.Name));
            return;
        }

        string where = SnmpAddress.Describe(manager.EndPoint);
        if (!ShouldProcess($"{where} {Mib.Describe(identity)}", Inform ? "Send SNMP inform" : "Send SNMP trap")) return;

        ISnmpNotificationSender sender = Context.Senders.Create(manager);
        SnmpNotificationBuilder notification = (Inform ? sender.Inform(identity) : sender.Trap(identity)).Add(payload);
        if (Uptime is { } uptime) notification = notification.WithUptime(uptime);
        if (TryRun(() => notification.SendAsync(StoppingToken), out bool delivered) && !delivered)
        {
            Failed(new SnmpUnreachableException(
                $"'{where}' did not acknowledge the inform ({manager.Retries + 1} attempt(s) of {manager.Timeout.TotalSeconds.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)}s)"), manager.Name);
        }
    }

    // Each name a varbind's object, each value typed by its MIB; what no loaded MIB types is refused before anything is sent.
    private List<global::Fathom.Snmp.Varbind> Payload()
    {
        List<global::Fathom.Snmp.Varbind> payload = [];
        if (Varbind is null) return payload;
        foreach (System.Collections.DictionaryEntry entry in Varbind)
        {
            string name = entry.Key.ToString() ?? string.Empty;
            Oid oid = Mib.Instance(Mib.Resolve(name)).Oid;
            object? given = entry.Value is PSObject wrapped ? wrapped.BaseObject : entry.Value;
            if (given is SnmpValue typed)
            {
                payload.Add(new global::Fathom.Snmp.Varbind(oid, typed));
                continue;
            }

            string text = LanguagePrimitives.ConvertTo<string>(given) ?? string.Empty;
            MibNode? definition = Mib.Find(oid);
            if (definition?.Syntax is null)
            {
                ThrowTerminatingError(new ErrorRecord(
                    new PSArgumentException($"no loaded MIB defines {name}, so the type of '{text}' is not known: give it as an SnmpValue, or load the MIB that defines it (Import-SnmpMib)"),
                    "UntypedValue", ErrorCategory.InvalidArgument, name));
            }

            try
            {
                payload.Add(new global::Fathom.Snmp.Varbind(oid, Mib.Parse(text, definition!)));
            }
            catch (Exception wrong) when (wrong is FormatException or OverflowException or ArgumentException)
            {
                ThrowTerminatingError(new ErrorRecord(new PSArgumentException($"'{text}' cannot be sent as {name}: {wrong.Message}", wrong), "InvalidSnmpValue", ErrorCategory.InvalidArgument, name));
            }
        }

        return payload;
    }
}

/// <summary>
/// The traps and informs a receiver hears, as they arrive: each one an <see cref="SnmpNotification"/> on the
/// pipeline, until you stop it, <c>-First</c> have arrived or <c>-Timeout</c> has passed.
/// </summary>
/// <remarks>
/// The receiver is the context's (its <c>Receivers</c> section), opened on first use and kept: this reads it and
/// lets it go, so the socket — and whatever arrives while nothing reads, up to its <c>Buffer</c> — outlives the
/// command, and the next <c>Receive-SnmpTrap</c> starts with the backlog. A receiver has one reader at a time.
/// </remarks>
[Cmdlet(VerbsCommunications.Receive, "SnmpTrap")]
[OutputType(typeof(SnmpNotification))]
public sealed class ReceiveSnmpTrapCommand : PSCmdlet
{
    /// <summary>The receiver, by its name in the context; the only one the context declares when omitted.</summary>
    [Parameter(Position = 0)]
    [ArgumentCompleter(typeof(FathomNameCompleter))]
    public string? Receiver { get; set; }

    /// <summary>Stop after this many notifications; never when omitted.</summary>
    [Parameter]
    [ValidateRange(1, int.MaxValue)]
    public int? First { get; set; }

    /// <summary>How long to listen (<c>30s</c>, <c>5m</c>); until stopped when omitted. Nothing arriving in time is not an error.</summary>
    [Parameter]
    [IntervalTransformation]
    public TimeSpan? Timeout { get; set; }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        FathomContext context = FathomContexts.Current(Runspace.DefaultRunspace);
        string name = Receiver ?? Declared(context);
        ISnmpNotificationReceiver receiver;
        IAsyncEnumerator<SnmpNotification> reading;
        using CancellationTokenSource listening = Timeout is { } timeout ? new(timeout, TimeProvider.System) : new();
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(PipelineStopToken, listening.Token);
        try
        {
            receiver = context.Receivers.Create(name);
            reading = receiver.GetAsyncEnumerator(stopping.Token);
        }
        catch (InvalidOperationException refused)
        {
            // Not declared, or already read (a script's own cursor, another runspace): both are said by the SDK.
            ThrowTerminatingError(new ErrorRecord(refused, "ReceiverUnavailable", ErrorCategory.ResourceUnavailable, name));
            return;
        }

        SnmpPipelineStream.Write(this, context, reading, First, $"Receiving on {name} ({receiver.EndPoint})", "notification(s)",
            notification => $"{notification.Kind} from {notification.Source?.Address}: {SnmpNotificationView.Notification(notification)}",
            stopping.Token);
        if (receiver.DroppedCount > 0)
            WriteWarning($"{name} has dropped {receiver.DroppedCount:N0} notification(s) its buffer could not hold since it opened");
    }

    // The receiver a bare Receive-SnmpTrap means: the one the context declares, or a question back.
    private static string Declared(FathomContext context)
    {
        ICollection<string> names = context.Options.Receivers.Keys;
        return names.Count switch
        {
            1 => names.Single(),
            0 => throw new PSInvalidOperationException(
                "the context declares no receiver: give it one (Set-FathomContext -Receivers @{ traps = @{ Bind = '0.0.0.0:162' } }, or Receivers: in the configuration) before receiving"),
            _ => throw new PSArgumentException(
                $"the context declares {names.Count} receivers ({string.Join(", ", names.Order(StringComparer.OrdinalIgnoreCase))}): say which with -Receiver"),
        };
    }
}

/// <summary>
/// <b>A notification as the shell reads it: the same record, named by the session's MIB.</b> The getters of the
/// members <c>Fathom.types.ps1xml</c> gives <see cref="SnmpNotification"/>, so <c>Where-Object Notification -eq linkDown</c>
/// works on any notification — one <c>Receive-SnmpTrap</c> wrote, or one a script read from a receiver itself.
/// </summary>
public static class SnmpNotificationView
{
    /// <summary>Which notification, as the MIB names its <c>snmpTrapOID.0</c>: <c>linkDown</c>.</summary>
    /// <param name="notification">The notification, as the shell holds it.</param>
    public static string Notification(PSObject notification) => Notification(Of(notification));

    /// <summary>The payload as the screen shows it: <c>ifIndex.2 = 2; ifAdminStatus.2 = down(2)</c>, a scalar by its bare name.</summary>
    /// <param name="notification">The notification, as the shell holds it.</param>
    public static string Payload(PSObject notification)
    {
        SnmpMib mib = Mib;
        return string.Join("; ", Of(notification).Varbinds.Select(varbind => $"{SnmpSampleView.Named(mib, varbind.Oid, mib.Describe(varbind.Oid))} = {mib.Format(varbind.Value, mib.Find(varbind.Oid))}"));
    }

    internal static string Notification(SnmpNotification notification) => Mib.Describe(notification.TrapOid);

    private static SnmpNotification Of(PSObject notification)
    {
        ArgumentNullException.ThrowIfNull(notification);
        return (SnmpNotification)notification.BaseObject;
    }

    // As SnmpSampleView: the session's MIB, or the built-in one where there is no runspace.
    private static SnmpMib Mib => Runspace.DefaultRunspace is { } runspace ? FathomContexts.Current(runspace).Mib : SnmpMib.Default;
}
