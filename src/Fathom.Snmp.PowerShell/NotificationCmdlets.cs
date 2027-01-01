// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Diagnostics.CodeAnalysis;
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using Fathom.Snmp;

namespace Fathom.PowerShell;

/// <summary>
/// The traps and informs a receiver hears, as they arrive: each one an <see cref="SnmpNotification"/> on the
/// pipeline, until you stop it, <c>-First</c> have arrived or <c>-Timeout</c> has passed.
/// </summary>
/// <remarks>
/// The receiver is the config's (its <c>Receivers</c> section), opened on first use and kept: this reads it and
/// lets it go, so the socket — and whatever arrives while nothing reads, up to its <c>Buffer</c> — outlives the
/// command, and the next <c>Receive-SnmpTrap</c> starts with the backlog. A receiver has one reader at a time.
/// </remarks>
[Cmdlet(VerbsCommunications.Receive, "SnmpTrap")]
[OutputType(typeof(SnmpNotification))]
public sealed class ReceiveSnmpTrapCommand : FathomCmdlet
{
    /// <summary>The receiver, by its name in the config; the only one the config declares when omitted.</summary>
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

    // Each notification with the name of the config's target it came from, as Target: a trap says an address.
    private static PSObject From(SnmpNotification notification, IReadOnlyDictionary<System.Net.IPAddress, SnmpTarget> senders)
    {
        var view = new PSObject(notification);
        view.Properties.Add(new PSNoteProperty("Target", notification.Source is { } from ? senders.GetValueOrDefault(from.Address)?.Name : null));
        return view;
    }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        FathomHost fathom = Session;
        string name = Receiver ?? Declared(fathom);
        ISnmpNotificationReceiver receiver;
        IAsyncEnumerator<SnmpNotification> reading;
        using CancellationTokenSource listening = Timeout is { } timeout ? new(timeout, TimeProvider.System) : new();
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(PipelineStopToken, listening.Token);
        try
        {
            receiver = fathom.Receivers.Create(name);
            reading = receiver.GetAsyncEnumerator(stopping.Token);
        }
        catch (InvalidOperationException refused)
        {
            // Not declared, or already read (a script's own cursor, another runspace): both are said by the SDK.
            ThrowTerminatingError(new ErrorRecord(refused, "ReceiverUnavailable", ErrorCategory.ResourceUnavailable, name));
            return;
        }

        IReadOnlyDictionary<System.Net.IPAddress, SnmpTarget> senders = fathom.Environments.ByAddressAsync(stopping.Token).GetAwaiter().GetResult();
        SnmpPipelineStream.Write(this, fathom, reading, First, $"Receiving on {name} ({receiver.EndPoint})", "notification(s)",
            notification => $"{notification.Kind} from {notification.Source?.Address}: {SnmpNotificationView.Notification(notification)}",
            stopping.Token, view: notification => From(notification, senders));
        if (receiver.DroppedCount > 0)
            WriteWarning($"{name} has dropped {receiver.DroppedCount:N0} notification(s) its buffer could not hold since it opened");
    }

    // The receiver a bare Receive-SnmpTrap means: the one the config declares, or a question back.
    private static string Declared(FathomHost fathom)
    {
        ICollection<string> names = fathom.Options.Receivers.Keys;
        return names.Count switch
        {
            1 => names.Single(),
            0 => throw new PSInvalidOperationException(
                "the config declares no receiver: give it one ($config['Receivers:traps:Bind'] = '0.0.0.0:162', or Receivers: in the config) before receiving"),
            _ => throw new PSArgumentException(
                $"the config declares {names.Count} receivers ({string.Join(", ", names.Order(StringComparer.OrdinalIgnoreCase))}): say which with -Receiver"),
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

    /// <summary>The payload as the screen shows it: <c>ifIndex.2 = 2; ifAdminStatus.2 = down(2)</c>.</summary>
    /// <param name="notification">The notification, as the shell holds it.</param>
    public static string Payload(PSObject notification)
    {
        SnmpMib mib = Mib;
        return SnmpText.Escape(string.Join("; ", Of(notification).Varbinds.Select(varbind => $"{mib.Describe(varbind.Oid)} = {mib.Format(varbind.Value, mib.Find(varbind.Oid))}")));
    }

    internal static string Notification(SnmpNotification notification) => Mib.Describe(notification.TrapOid);

    private static SnmpNotification Of(PSObject notification)
    {
        ArgumentNullException.ThrowIfNull(notification);
        return (SnmpNotification)notification.BaseObject;
    }

    // As SnmpSampleView: the session's MIB, or the built-in one where there is no runspace.
    private static SnmpMib Mib => Runspace.DefaultRunspace is { } runspace ? FathomHosts.Current(runspace).Mib : SnmpMib.Default;
}

/// <summary>
/// <b>Send a trap, or an inform, to a manager.</b> The notification by its MIB name (<c>linkDown</c>), its payload as
/// a hashtable of names and values typed by their MIB definitions, sent through the config's sender for the
/// manager: a name in the config, an address, or the endpoint a receiver listens on.
/// </summary>
/// <remarks>
/// A trap is sent once and not answered. <c>-Inform</c> asks the manager to acknowledge it, retransmitting up to the
/// target's <c>Retries</c>; an inform nobody acknowledges is an error naming the manager. Nothing is written on
/// success, as for any Send verb; <c>-PassThru</c> writes the notification that went.
/// </remarks>
/// <example>
///   <code>Send-SnmpTrap -Target nms-1 -Notification linkDown -Payload @{ 'ifIndex.2' = 2 }</code>
/// </example>
[Cmdlet(VerbsCommunications.Send, "SnmpTrap", SupportsShouldProcess = true)]
[OutputType(typeof(SnmpNotification))]
public sealed class SendSnmpTrapCommand : SnmpCmdletBase
{
    /// <summary>The notification, by its MIB name (<c>linkDown</c>, <c>coldStart</c>) or a dotted OID.</summary>
    [Parameter(Mandatory = true, Position = 1)]
    [ArgumentCompleter(typeof(MibNameCompleter))]
    public string Notification { get; set; } = string.Empty;

    /// <summary>
    /// The varbinds it carries: object names (or OIDs) to values, each value typed by its MIB definition, so an
    /// enumeration takes its label (<c>@{ 'ifOperStatus.2' = 'down' }</c>). A value already an <c>SnmpValue</c> is sent as it is.
    /// The varbinds go in tree order, or in the order an <c>[ordered]</c> hashtable gives.
    /// </summary>
    [Parameter(Position = 2)]
    [SuppressMessage("Usage", "CA2227:Collection properties should be read only", Justification = "A PowerShell parameter binds a hashtable.")]
    public System.Collections.IDictionary? Payload { get; set; }

    /// <summary>The sender's uptime at the event (<c>sysUpTime.0</c>); how long this session's process has been up when not given.</summary>
    [Parameter]
    public TimeSpan? Uptime { get; set; }

    /// <summary>Send an InformRequest, which the manager acknowledges, rather than a trap.</summary>
    [Parameter]
    public SwitchParameter Inform { get; set; }

    /// <summary>Write the notification that went.</summary>
    [Parameter]
    public SwitchParameter PassThru { get; set; }

    /// <inheritdoc/>
    protected override void ProcessTarget()
    {
        SnmpMib mib = Mib;
        Selection selected = Destination;
        SnmpTarget manager = selected.Target;
        if (Inform && manager.Version == SnmpVersion.V1)
            throw FathomRefusals.Refused("SNMPv1 has no inform (RFC 1157): send one with -Version V2c or V3, or a trap without -Inform", "InformNotSupported", ErrorCategory.InvalidArgument, manager.Name);
        Oid identity = Oid.TryParse(Notification, out Oid dotted) ? dotted : mib.Resolve(Notification).Oid;

        var payload = new List<Varbind>();
        foreach (System.Collections.DictionaryEntry entry in Payload ?? new System.Collections.Hashtable())
        {
            string name = entry.Key.ToString() ?? string.Empty;
            SnmpObjectReference instance = mib.Resolve(name);
            object? given = entry.Value is PSObject wrapped ? wrapped.BaseObject : entry.Value;
            MibNode? found = mib.Find(instance.Oid);
            try
            {
                payload.Add(new Varbind(instance.Oid, given switch
                {
                    SnmpValue value => value,
                    _ when found?.IsObjectType == true => mib.Parse(Convert.ToString(given, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty, found),
                    _ => throw new FormatException($"no loaded MIB defines {name}, so the type of '{given}' is not known: give an SnmpValue, or load the MIB that defines it"),
                }));
            }
            catch (Exception wrong) when (wrong is FormatException or OverflowException)
            {
                ThrowTerminatingError(new ErrorRecord(new PSArgumentException(wrong.Message, wrong), "InvalidSnmpValue", ErrorCategory.InvalidArgument, entry.Value));
                return;
            }
        }

        string kind = Inform ? "inform" : "trap";
        // A hashtable has no order, so its varbinds go in tree order, which is the order of a notification's OBJECTS
        // clause for the MIBs that matter (linkDown: ifIndex, ifAdminStatus, ifOperStatus); [ordered]@{} keeps its own.
        if (Payload is not System.Collections.Specialized.IOrderedDictionary) payload.Sort((left, right) => left.Oid.CompareTo(right.Oid));
        if (!ShouldProcess(manager.Name, $"Send {kind} {Notification}")) return;

        ISnmpNotificationSender sender = Session.Senders.Create(manager, selected.Node?.Path);
        SnmpNotificationBuilder built = (Inform ? sender.Inform(identity) : sender.Trap(identity)).Add(payload);
        if (Uptime is { } uptime) built = built.WithUptime(uptime);
        SnmpNotification notification = built.Build();
        if (!TryRun(async () => await sender.SendAsync(notification, StoppingToken).ConfigureAwait(false), out bool went)) return;

        if (!went)
        {
            WriteError(new ErrorRecord(
                new TimeoutException($"{manager.Name} did not acknowledge the inform within {manager.Retries + 1} attempt(s) of {manager.Timeout.TotalSeconds:0.###}s"),
                "InformNotAcknowledged", ErrorCategory.OperationTimeout, manager.Name));
            return;
        }

        if (PassThru) WriteObject(notification);
    }
}
