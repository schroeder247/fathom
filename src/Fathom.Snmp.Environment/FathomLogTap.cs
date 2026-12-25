// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.Logging;

namespace Fathom;

/// <summary>
/// <b>Rules as a sink.</b> The data plane writes every sample it sees through it once, and each rule logs its message
/// when it becomes true of an object, and once more when it is over, with the sample's provenance — environment, scope,
/// target — its object and its value as structured properties, at the rule's level. It lives at the plane, not in the
/// tree, because a sample is only fully stamped once it has left the environment; below the plane nothing is done with data.
/// </summary>
public sealed class FathomLogTap : IFathomSampleSink
{
    private readonly ILogger _logger;
    private readonly FathomAlerting _alerting = new();
    private readonly HashSet<FathomLogRule> _failed = new(ReferenceEqualityComparer.Instance);   // which rules have said their failure

    /// <summary>A tap for these rules.</summary>
    /// <param name="logger">Where matches are logged — <c>Fathom.Rules.{environment}</c> for the hosted plane.</param>
    /// <param name="rules">The rules.</param>
    public FathomLogTap(ILogger logger, IReadOnlyList<FathomLogRule> rules)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        Follow(rules ?? throw new ArgumentNullException(nameof(rules)));
    }

    /// <summary>Judge by these rules from now on; what a rule that is among them still has said is not said again.</summary>
    internal void Follow(IReadOnlyList<FathomLogRule> rules) => _alerting.Follow(rules);

    /// <summary>Evaluate every rule against the sample and log what changed.</summary>
    /// <param name="sample">The sample.</param>
    /// <param name="cancellationToken">Unused: a rule is evaluated synchronously.</param>
    public ValueTask WriteAsync(SnmpVariableSample sample, CancellationToken cancellationToken = default)
    {
        Write(sample);
        return ValueTask.CompletedTask;
    }

    /// <summary>Raised when the rules have said what they say of a sample: <see cref="FathomJudged"/>.</summary>
    internal event Action<SnmpVariableSample>? Judged;

    /// <summary>The synchronous form.</summary>
    /// <param name="sample">The sample.</param>
    public void Write(SnmpVariableSample sample)
    {
        ArgumentNullException.ThrowIfNull(sample);
        foreach (FathomAlert alert in _alerting.Judge(sample, rule => _logger.IsEnabled(rule.Level), Failed))
        {
            string value = sample.Failure?.Message ?? FathomAlert.Speed(sample) ?? sample.Value.ToString();
            string about = alert.Interface is { } port ? $"{FathomAlert.Device(sample)} {port}" : FathomAlert.Device(sample);
            string? over = SnmpInterfaces.Elapsed(alert.Duration);
            if (alert.State is FathomAlertState.Cleared) FathomLog.RuleCleared(_logger, alert.Rule.Level, over, alert.Rule.Message, about, sample.Environment, sample.Scope, sample.Target, alert.Interface, sample.Object.Name, value, sample.At);
            else FathomLog.Rule(_logger, alert.Rule.Level, alert.Rule.Message, about, sample.Environment, sample.Scope, sample.Target, alert.Interface, sample.Object.Name, value, sample.At);
        }

        Judged?.Invoke(sample);

        void Failed(FathomLogRule rule, Exception failure)
        {
            if (_failed.Add(rule)) FathomLog.RuleFailed(_logger, failure, rule.Message, sample.Target, sample.Object.Name);
        }
    }
}
