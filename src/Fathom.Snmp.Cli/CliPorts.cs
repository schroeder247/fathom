// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.CommandLine;
using System.Globalization;
using Fathom.Mibs;
using Fathom.Snmp;

namespace Fathom.Cli;

/// <summary><c>fathom ports</c>: a device's interfaces as one list (<see cref="SnmpInterfaces"/>), over one device or a scope.</summary>
internal sealed partial class CliApp
{
    /// <summary><c>ports</c>: each interface a line, or the ones that are down, losing packets or busy.</summary>
    internal Task<int> PortsAsync(ParseResult parse, CancellationToken cancellationToken) => WithReachAsync(parse, async reach =>
    {
        bool down = parse.GetValue(_syntax.Down), errors = parse.GetValue(_syntax.Errors);
        int? busy = parse.GetValue(_syntax.Busy);
        TimeSpan? over = parse.GetValue(_syntax.Over) ?? (busy is null ? null : SnmpInterfaces.DefaultOver);
        await using CliSource at = await reach.AtAsync(parse.GetRequiredValue(_syntax.Target), cancellationToken).ConfigureAwait(false);

        // Every device at once, each answering for itself: watched side by side, a scope takes no longer than one switch.
        // One that does not answer is named with why, and the rest are still listed.
        ISnmpQueryable[] devices = at.Source is IFathomScope scope and not IFathomTargetNode ? [.. scope.Targets] : [at.Source];
        (string Target, IReadOnlyList<SnmpInterface>? Ports, SnmpException? Failure)[] read = await Task.WhenAll(devices.Select(async (device, place) =>
        {
            string target = at.Targets.Count > place ? at.Targets[place].Name : string.Empty;
            try { return (target, (IReadOnlyList<SnmpInterface>?)await device.InterfacesAsync(over, cancellationToken: cancellationToken).ConfigureAwait(false), (SnmpException?)null); }
            catch (SnmpException failure) when (devices.Length > 1) { return (target, null, failure); }
        })).ConfigureAwait(false);

        // A person reads 1 Gbps and 3d 4h; a program reads the bits and the seconds.
        CliOutputFormat format = Format(parse);
        bool shown = format is CliOutputFormat.Text or CliOutputFormat.Table;
        string[] watched = over is null ? [] : shown ? ["in", "out", "busy", "errors/s"] : ["in_bps", "out_bps", "busy_percent", "errors_per_second"];
        await using CliRecordWriter output = CliRecordWriter.Create(format, _out,
            shown ? ["target", "port", "status", "since", "speed", "errors", "discards", .. watched, "alias"]
                : ["target", "index", "port", "admin_status", "oper_status", "since_seconds", "speed_bps", "errors", "discards", .. watched, "alias"],
            textHeader: true);
        foreach ((string target, IReadOnlyList<SnmpInterface>? ports, SnmpException? failure) in read)
        {
            if (failure is not null) await _error.WriteLineAsync($"fathom: {target}: {reach.Explain(failure, target)}").ConfigureAwait(false);
            foreach (SnmpInterface port in ports ?? [])
            {
                if ((down && !port.IsDown) || (errors && !port.HasErrors) || (busy is { } least && !(port.Utilization >= least))) continue;
                object?[] rates = over is null ? []
                    : shown ? [SnmpInterfaces.BitRate(port.InRate), SnmpInterfaces.BitRate(port.OutRate), port.Utilization is { } percent ? string.Create(CultureInfo.InvariantCulture, $"{percent:0.#}%") : null, port.ErrorRate is { } rate ? rate.ToString("0.##", CultureInfo.InvariantCulture) : null]
                    : [port.InRate, port.OutRate, port.Utilization, port.ErrorRate];
                await output.WriteAsync(new CliRecord(null, shown
                    ? [port.Target, port.Name, Status(reach.Mib, port), SnmpInterfaces.Elapsed(port.Since), SnmpInterfaces.BitRate(port.Speed), port.Errors, port.Discards, .. rates, port.Alias]
                    : [port.Target, port.Index, port.Name, Label(reach.Mib, IfMib.IfAdminStatus, (int?)port.AdminStatus), Label(reach.Mib, IfMib.IfOperStatus, (int?)port.OperStatus), port.Since?.TotalSeconds, port.Speed, port.Errors, port.Discards, .. rates, port.Alias])).ConfigureAwait(false);
            }
        }

        return CliExit.Of(read.Count(one => one.Failure is null), [.. read.Select(one => one.Failure).OfType<Exception>()]);
    }, cancellationToken);

    // A port somebody switched off is disabled, whatever its link says; any other is what its link says it is.
    private static string? Status(SnmpMib mib, SnmpInterface port)
        => port.AdminStatus is IfMib.IfAdminStatusValue.Down ? "disabled" : Label(mib, IfMib.IfOperStatus, (int?)port.OperStatus);

    private static string? Label(SnmpMib mib, SnmpObjectReference column, int? value)
        => value is { } said ? mib.Format(SnmpValue.Integer(said), mib.Find(column.Oid)) : null;
}
