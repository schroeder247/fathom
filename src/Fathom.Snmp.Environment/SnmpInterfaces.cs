// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using Fathom.Mibs;
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>One interface of one device, as an operator asks after it</b>: its name, whether it is up and since when, how fast it
/// is, what has gone wrong on it, and — when it was watched for a while — how busy it is. The join of IF-MIB's
/// <c>ifTable</c> and <c>ifXTable</c> (RFC 2863), which split those answers between them.
/// </summary>
/// <param name="Target">The device.</param>
/// <param name="Index">The interface's <c>ifIndex</c>.</param>
/// <param name="Name">What the device calls it: <c>ifName</c> (<c>Gi1/0/1</c>), or <c>ifDescr</c> where it gives none.</param>
public sealed record SnmpInterface(string Target, int Index, string Name)
{
    /// <summary>What the operator calls it (<c>ifAlias</c>, the port's description on most switches); <see langword="null"/> when nobody has said.</summary>
    public string? Alias { get; init; }

    /// <summary>What it is set to be.</summary>
    public IfMib.IfAdminStatusValue? AdminStatus { get; init; }

    /// <summary>What it is.</summary>
    public IfMib.IfOperStatusValue? OperStatus { get; init; }

    /// <summary>Whether it is down and should not be: set up, and not carrying. One that is switched off is not down.</summary>
    public bool IsDown => AdminStatus is IfMib.IfAdminStatusValue.Up && OperStatus is IfMib.IfOperStatusValue.Down or IfMib.IfOperStatusValue.LowerLayerDown;

    /// <summary>Its speed in bits a second: <c>ifHighSpeed</c>, which holds what <c>ifSpeed</c> cannot (past 4.29 Gb/s); <see langword="null"/> when the device does not say.</summary>
    public ulong? Speed { get; init; }

    /// <summary>How long it has been as it is; <see langword="null"/> when the device's clock cannot say.</summary>
    public TimeSpan? Since { get; init; }

    /// <summary>Packets in and out that were dropped for an error in them, since the counters began; <see langword="null"/> when it does not count them.</summary>
    public ulong? Errors { get; init; }

    /// <summary>Packets in and out that were dropped with nothing wrong in them, for want of room, since the counters began.</summary>
    public ulong? Discards { get; init; }

    /// <summary>Bits a second coming in, over the time it was watched; <see langword="null"/> when it was not, or its counters began again meanwhile.</summary>
    public double? InRate { get; init; }

    /// <summary>Bits a second going out, over the time it was watched.</summary>
    public double? OutRate { get; init; }

    /// <summary>Errors and discards a second, over the time it was watched.</summary>
    public double? ErrorRate { get; init; }

    /// <summary>How busy the busier direction was, as a percentage of <see cref="Speed"/>; <see langword="null"/> without a rate or a speed.</summary>
    public double? Utilization => Speed is > 0 and { } speed && (InRate ?? OutRate) is not null ? Math.Max(InRate ?? 0, OutRate ?? 0) / speed * 100 : null;

    /// <summary>Whether packets are being lost on it: over the time it was watched, or ever when it was not.</summary>
    public bool HasErrors => ErrorRate is { } rate ? rate > 0 : Errors > 0 || Discards > 0;

    /// <inheritdoc/>
    public override string ToString() => $"{Target}:{Name}";
}

/// <summary>
/// <b>A device's interfaces as one list.</b> A derived view over typed columns, as <see cref="SnmpTopology"/> is: only the
/// columns it answers with are walked, and a rate is the difference of two readings of the counters
/// (<see cref="FathomAnalysis.Rates"/>), whose rules on wraps and restarts it keeps.
/// </summary>
public static class SnmpInterfaces
{
    // Each counter as the wide one and the one it widened: a device that has the 64-bit counter is read by it.
    private static readonly SnmpObjectReference[] Counters =
    [
        IfMib.IfHCInOctets, IfMib.IfHCOutOctets, IfMib.IfInOctets, IfMib.IfOutOctets,
        IfMib.IfInErrors, IfMib.IfOutErrors, IfMib.IfInDiscards, IfMib.IfOutDiscards,
    ];

    private static readonly SnmpObjectReference[] Words =
        [IfMib.IfDescr, IfMib.IfAdminStatus, IfMib.IfOperStatus, IfMib.IfSpeed, IfMib.IfLastChange, IfMib.IfName, IfMib.IfHighSpeed, IfMib.IfAlias];

    /// <summary>How long to watch for a rate when nobody says: a switch refreshes its counters every second to every ten, and five shows one without a long wait.</summary>
    public static TimeSpan DefaultOver { get; } = TimeSpan.FromSeconds(5);

    /// <summary>The device's interfaces, in <c>ifIndex</c> order.</summary>
    /// <param name="device">The device.</param>
    /// <param name="over">How long to watch the counters for a rate; none is worked out when not given.</param>
    /// <param name="clock">What the watching is timed by; the system's when not given.</param>
    /// <param name="cancellationToken">A cancellation token, which reaches the socket.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="over"/> is not a length of time.</exception>
    public static async ValueTask<IReadOnlyList<SnmpInterface>> InterfacesAsync(this ISnmpQueryable device, TimeSpan? over = null, TimeProvider? clock = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(device);
        if (over is { } given) ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(given, TimeSpan.Zero, nameof(over));
        string target = device switch { IFathomTargetNode node => node.Target.Name, ISnmpChannel channel => channel.Target.Name, _ => "device" };

        List<SnmpVariableSample> words = await ReadAsync(device, Words, cancellationToken).ConfigureAwait(false);
        List<SnmpVariableSample> counted = await ReadAsync(device, Counters, cancellationToken).ConfigureAwait(false);
        Dictionary<Oid, double> rates = [];
        if (over is { } interval)
        {
            await Task.Delay(interval, clock ?? TimeProvider.System, cancellationToken).ConfigureAwait(false);
            List<SnmpVariableSample> again = await ReadAsync(device, Counters, cancellationToken).ConfigureAwait(false);
            await foreach (FathomMeasurement rate in counted.Concat(again).ToAsyncEnumerable().Rates().WithCancellation(cancellationToken).ConfigureAwait(false))
                rates[rate.Object.Oid] = rate.Value;
        }

        Dictionary<Oid, SnmpValue> said = [];
        foreach (SnmpVariableSample sample in words.Concat(counted))
            if (!sample.Value.IsException) said[sample.Object.Oid] = sample.Value;
        // A device that answers a column with the wrong type has not said it: one odd cell does not lose the port, nor the list.
        TimeSpan? Clock(Oid oid) => said.TryGetValue(oid, out SnmpValue value) && value.Type is SmiType.TimeTicks ? value.As<TimeSpan>() : null;
        TimeSpan? up = Clock(SnmpNotifications.SysUpTime0);

        Oid descriptions = IfMib.IfDescr.Oid, states = IfMib.IfOperStatus.Oid;
        return
        [
            .. said.Keys.Where(oid => oid.StartsWith(states) || oid.StartsWith(descriptions)).Select(oid => (int)oid[^1]).Distinct().Order().Select(index =>
            {
                ulong? Number(Oid column) => said.TryGetValue(column.Append((uint)index), out SnmpValue value) && value.TryGetUInt64(out ulong number) ? number : null;
                string? Text(Oid column) => said.TryGetValue(column.Append((uint)index), out SnmpValue value) && value.Type is SmiType.OctetString && value.As<string>() is { Length: > 0 } text ? text : null;
                double? Rate(Oid column) => rates.TryGetValue(column.Append((uint)index), out double rate) ? rate : null;

                return new SnmpInterface(target, index, Text(IfMib.IfName.Oid) ?? Text(IfMib.IfDescr.Oid) ?? index.ToString(CultureInfo.InvariantCulture))
                {
                    Alias = Text(IfMib.IfAlias.Oid),
                    AdminStatus = (IfMib.IfAdminStatusValue?)Number(IfMib.IfAdminStatus.Oid),
                    OperStatus = (IfMib.IfOperStatusValue?)Number(IfMib.IfOperStatus.Oid),
                    // ifHighSpeed is in millions and rounds a slower link to 0; ifSpeed is 0 where the device does not know.
                    Speed = Number(IfMib.IfHighSpeed.Oid) is > 0 and { } millions ? millions * 1_000_000 : Number(IfMib.IfSpeed.Oid) is > 0 and { } bits ? bits : null,
                    // ifLastChange is sysUpTime as it was then; one later than now is of a clock that has wrapped since.
                    Since = up is { } now && Clock(IfMib.IfLastChange.Oid.Append((uint)index)) is { } then && then <= now ? now - then : null,
                    Errors = Sum(Number(IfMib.IfInErrors.Oid), Number(IfMib.IfOutErrors.Oid)),
                    Discards = Sum(Number(IfMib.IfInDiscards.Oid), Number(IfMib.IfOutDiscards.Oid)),
                    InRate = (Rate(IfMib.IfHCInOctets.Oid) ?? Rate(IfMib.IfInOctets.Oid)) * 8,
                    OutRate = (Rate(IfMib.IfHCOutOctets.Oid) ?? Rate(IfMib.IfOutOctets.Oid)) * 8,
                    ErrorRate = ((double?[])[Rate(IfMib.IfInErrors.Oid), Rate(IfMib.IfOutErrors.Oid), Rate(IfMib.IfInDiscards.Oid), Rate(IfMib.IfOutDiscards.Oid)])
                        .Where(rate => rate is not null).DefaultIfEmpty(null).Aggregate((sum, rate) => sum + rate),
                };
            }),
        ];
    }

    /// <summary>Bits a second as a person says them: <c>1 Gbps</c>, <c>942.1 Mbps</c>.</summary>
    /// <param name="bits">The speed or the rate; <see langword="null"/> when unknown.</param>
    public static string? BitRate(double? bits)
    {
        if (bits is not { } rate) return null;
        string[] units = ["bps", "kbps", "Mbps", "Gbps", "Tbps"];
        int unit = 0;
        for (; rate >= 999.95 && unit < units.Length - 1; unit++) rate /= 1000;
        return string.Create(CultureInfo.InvariantCulture, $"{rate:0.#} {units[unit]}");
    }

    /// <summary>How long as a person says it, in its two largest units: <c>3d 4h</c>, <c>12m 5s</c>.</summary>
    /// <param name="since">How long; <see langword="null"/> when unknown.</param>
    public static string? Elapsed(TimeSpan? since) => since switch
    {
        null => null,
        { Days: > 0 and var days, Hours: var hours } => $"{days}d {hours}h",
        { Hours: > 0 and var hours, Minutes: var minutes } => $"{hours}h {minutes}m",
        { Minutes: > 0 and var minutes, Seconds: var seconds } => $"{minutes}m {seconds}s",
        { Seconds: var seconds } => $"{seconds}s",
    };

    private static ulong? Sum(ulong? one, ulong? other) => one is null && other is null ? null : (one ?? 0) + (other ?? 0);

    // sysUpTime first: it is what tells a counter that wrapped from an agent that started again. A column the device
    // does not have answers nothing, on every version, which a GET of it on v1 would not.
    private static async Task<List<SnmpVariableSample>> ReadAsync(ISnmpQueryable device, IReadOnlyList<SnmpObjectReference> columns, CancellationToken cancellationToken)
    {
        List<SnmpVariableSample> read = await device.GetAsync([SnmpV2Mib.SysUpTime], cancellationToken).ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (SnmpObjectReference column in columns)
            read.AddRange(await device.WalkAsync(column, cancellationToken).ToListAsync(cancellationToken).ConfigureAwait(false));
        SnmpSingleTarget.Ensure(read, nameof(InterfacesAsync));
        return read;
    }
}
