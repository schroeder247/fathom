// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using System.Runtime.CompilerServices;
using Fathom.Mibs;

namespace Fathom;

/// <summary>What has become of an alert, in the words SNMP's own alarms use (ALARM-MIB, RFC 3877).</summary>
public enum FathomAlertState
{
    /// <summary>The rule has become true, and stayed so for as long as it asks.</summary>
    Raised,

    /// <summary>It is still true, and the rule asks to hear so again.</summary>
    Repeated,

    /// <summary>It is no longer true.</summary>
    Cleared,
}

/// <summary><b>An alert</b>: a rule that became true of one object of one device, or stopped being.</summary>
/// <param name="Rule">The rule.</param>
/// <param name="State">Raised, repeated or cleared.</param>
/// <param name="Sample">The sample that said so.</param>
/// <param name="Since">When the rule became true.</param>
public sealed record FathomAlert(FathomLogRule Rule, FathomAlertState State, SnmpVariableSample Sample, DateTimeOffset Since)
{
    /// <summary>How long the rule has been true, or was.</summary>
    public TimeSpan Duration => Sample.At - Since;

    /// <summary>
    /// The port it is about, as its operator knows it: <c>Gi1/0/5 (uplink to core)</c>, the interface's name and its alias, when
    /// the variable polls <c>ifName</c> (or <c>ifDescr</c>) and <c>ifAlias</c> beside what the rule is about. <see langword="null"/> otherwise.
    /// </summary>
    public string? Interface => Rule.PerDevice ? null : InterfaceOf(Sample);

    /// <summary>What it is about: the device by its path, and the port and the object unless the rule is the device's.</summary>
    public string Subject
    {
        get
        {
            string device = Device(Sample);
            return Rule.PerDevice ? device : $"{device} {(Interface is { } port ? port + " " : string.Empty)}{Sample.Object.Name}";
        }
    }

    // Only for the interfaces' own two tables, whose rows are ifIndex: another table's row 5 is not port 5.
    private static string? InterfaceOf(SnmpVariableSample sample)
    {
        if (!sample.Object.Oid.StartsWith(IfMib.IfTable.Oid) && !sample.Object.Oid.StartsWith(IfMib.IfXTable.Oid)) return null;
        string? name = sample.Column("ifName") is { Length: > 0 } named ? named : sample.Column("ifDescr");
        string? alias = sample.Column("ifAlias");
        return (name, alias) switch
        {
            ({ Length: > 0 }, { Length: > 0 }) when alias != name => $"{name} ({alias})",
            ({ Length: > 0 }, _) => name,
            _ => alias is { Length: > 0 } ? alias : null,
        };
    }

    // The device by its path, without the parts it does not have: a target of an environment has no scope.
    internal static string Device(SnmpVariableSample sample)
        => string.Join('/', ((string?[])[sample.Environment, sample.Scope, sample.Target]).Where(part => part is { Length: > 0 }));

    // How long, as a person says it, in its two largest units: 3d 4h, 12m 5s.
    internal static string Elapsed(TimeSpan since) => since switch
    {
        { Days: > 0 and var days, Hours: var hours } => $"{days}d {hours}h",
        { Hours: > 0 and var hours, Minutes: var minutes } => $"{hours}h {minutes}m",
        { Minutes: > 0 and var minutes, Seconds: var seconds } => $"{minutes}m {seconds}s",
        { Seconds: var seconds } => $"{seconds}s",
    };

    // How fast, for a counter: what it has counted since the device started says nothing to who reads an alert.
    internal static string? Speed(SnmpVariableSample sample)
        => sample.Rate is { } rate ? string.Create(CultureInfo.InvariantCulture, $"{rate:0.##}{(sample.Definition?.Units is { Length: > 0 } units ? " " + units : string.Empty)}/s") : null;

    /// <summary>The alert as one line: <c>port is down: campus/a-sw-01 Gi1/0/3 ifOperStatus.3 = down</c>, <c>cleared after 12m 5s: port is down: …</c>.</summary>
    public override string ToString()
    {
        string over = State is FathomAlertState.Cleared ? $"cleared after {Elapsed(Duration)}: " : string.Empty;
        string said = Sample.Failure is { } failure ? $": {failure.Message}" : Rule.PerDevice ? string.Empty : $" = {Speed(Sample) ?? Sample.Text}";
        return $"{over}{(Rule.Message.Length > 0 ? Rule.Message + ": " : string.Empty)}{Subject}{said}";
    }
}

/// <summary>Alerts from a stream of samples.</summary>
public static class FathomAlerts
{
    /// <summary>
    /// <b>What the rules say of the stream, once each time it changes.</b> An alert is raised when a rule becomes true of an
    /// object — of a device, for a rule that names no object — and has stayed true for its <see cref="FathomLogRule.For"/>;
    /// it is cleared when the rule stops being true. Time is the samples' own, so a replay raises what the live stream did.
    /// </summary>
    /// <param name="samples">The stream: the plane, a watch, a store's history.</param>
    /// <param name="rules">The rules.</param>
    /// <remarks>
    /// A device that does not answer has said nothing of its objects, so an alert on one stays as it was until the device
    /// answers. A rule that throws for a sample is not asked further of that sample.
    /// </remarks>
    public static IAsyncEnumerable<FathomAlert> Alerts(this IAsyncEnumerable<SnmpVariableSample> samples, params IEnumerable<FathomLogRule> rules)
    {
        ArgumentNullException.ThrowIfNull(samples);
        ArgumentNullException.ThrowIfNull(rules);
        var alerting = new FathomAlerting();
        alerting.Follow([.. rules]);
        return alerting.JudgeAsync(samples);
    }
}

/// <summary>
/// Rules and what each has already said: the state between one sample and the next. It holds an entry only for what is true
/// now, and is safe to share, because after a reload the reader that is finishing and the one that took over both judge.
/// </summary>
internal sealed class FathomAlerting
{
    private readonly Lock _gate = new();
    private (FathomLogRule Rule, Dictionary<Series, Standing> Standing)[] _rules = [];

    // One object of one device; no object for a rule about the device.
    private readonly record struct Series(string? Environment, string? Scope, string? Target, SnmpObjectReference Object);

    // Since when the rule has been true, when it was last said (never, while it waits out its For), and the last sample.
    private readonly record struct Standing(DateTimeOffset Since, DateTimeOffset? Said, DateTimeOffset Last);

    /// <summary>Judge by these rules from now on; what a rule among the ones before has said is kept.</summary>
    public void Follow(IReadOnlyList<FathomLogRule> rules)
    {
        using Lock.Scope gate = _gate.EnterScope();
        _rules = [.. rules.Select(rule => (rule, _rules.FirstOrDefault(before => ReferenceEquals(before.Rule, rule) || (rule.Text is { } text && before.Rule.Text == text)).Standing ?? []))];
    }

    /// <summary>The alerts of a stream.</summary>
    public async IAsyncEnumerable<FathomAlert> JudgeAsync(IAsyncEnumerable<SnmpVariableSample> samples, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await foreach (SnmpVariableSample sample in samples.WithCancellation(cancellationToken).ConfigureAwait(false))
            foreach (FathomAlert alert in Judge(sample)) yield return alert;
    }

    /// <summary>What the rules say of one sample.</summary>
    /// <param name="sample">The sample.</param>
    /// <param name="asked">Which rules to ask; every one when <see langword="null"/>.</param>
    /// <param name="failed">Told of a rule that threw.</param>
    public IReadOnlyList<FathomAlert> Judge(SnmpVariableSample sample, Func<FathomLogRule, bool>? asked = null, Action<FathomLogRule, Exception>? failed = null)
    {
        List<FathomAlert>? alerts = null;
        using Lock.Scope gate = _gate.EnterScope();
        foreach ((FathomLogRule rule, Dictionary<Series, Standing> standing) in _rules)
        {
            if (asked?.Invoke(rule) is false) continue;
            // Each rule is judged on its own: a When that throws for this sample -- a text rule asking a number of a
            // string -- is that rule's failure, and neither ends the reader nor silences the rules beside it.
            try
            {
                if (Judge(rule, standing, sample) is { } alert) (alerts ??= []).Add(alert);
            }
#pragma warning disable CA1031 // a rule is the config's code; whatever it throws is reported, never the reader's end
            catch (Exception failure) when (failure is not OperationCanceledException)
#pragma warning restore CA1031
            {
                failed?.Invoke(rule, failure);
            }
        }

        return alerts ?? (IReadOnlyList<FathomAlert>)[];
    }

    private static FathomAlert? Judge(FathomLogRule rule, Dictionary<Series, Standing> standing, SnmpVariableSample sample)
    {
        bool admitted = rule.Admits?.Invoke(sample) ?? true;
        if (rule.PerDevice && !admitted) return null;                                    // another watch's sample says nothing of this one's device
        bool matched = admitted && rule.When(sample);
        var series = new Series(sample.Environment, sample.Scope, sample.Target, rule.PerDevice ? default : sample.Object);
        bool stands = standing.TryGetValue(series, out Standing was);
        if (stands && sample.At < was.Last) return null;                                 // overtaken by a later one, which has been judged

        if (!matched)
        {
            // Silence is not an answer: a port of a switch that went dark is not known to be up.
            if (!stands || (sample.IsFailure && !rule.PerDevice)) return null;
            standing.Remove(series);
            return was.Said is null ? null : new FathomAlert(rule, FathomAlertState.Cleared, sample, was.Since);
        }

        if (!stands) was = new Standing(sample.At, null, sample.At);
        FathomAlertState? state = was.Said switch
        {
            null when sample.At - was.Since >= rule.For => FathomAlertState.Raised,
            { } said when sample.At - said >= rule.Repeat => FathomAlertState.Repeated,
            _ => null,
        };
        standing[series] = was with { Said = state is null ? was.Said : sample.At, Last = sample.At };
        return state is { } now ? new FathomAlert(rule, now, sample, was.Since) : null;
    }
}
