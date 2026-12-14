// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Management.Automation;
using System.Management.Automation.Runspaces;

namespace Fathom.PowerShell;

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

    /// <summary>The payload as the screen shows it: <c>ifIndex.2 = 2; ifAdminStatus.2 = down(2)</c>.</summary>
    /// <param name="notification">The notification, as the shell holds it.</param>
    public static string Payload(PSObject notification)
    {
        SnmpMib mib = Mib;
        return string.Join("; ", Of(notification).Varbinds.Select(varbind => $"{mib.Describe(varbind.Oid)} = {mib.Format(varbind.Value, mib.Find(varbind.Oid))}"));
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
