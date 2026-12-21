// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.Logging;

namespace Fathom;

/// <summary>
/// <b>Rules as a sink.</b> The data plane writes every sample it sees through it once, and each rule that
/// matches logs its message with the sample's provenance — environment, scope, target — its object and its
/// value as structured properties, at the rule's level. It lives at the plane, not in the tree, because a
/// sample is only fully stamped once it has left the environment; below the plane nothing is done with data.
/// </summary>
public sealed class FathomLogTap : IFathomSampleSink
{
    private readonly ILogger _logger;
    private readonly IReadOnlyList<FathomLogRule> _rules;
    private readonly bool[] _failed;                                             // which rules have said their failure

    /// <summary>A tap for these rules.</summary>
    /// <param name="logger">Where matches are logged — <c>Fathom.Rules.{environment}</c> for the hosted plane.</param>
    /// <param name="rules">The rules.</param>
    public FathomLogTap(ILogger logger, IReadOnlyList<FathomLogRule> rules)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _rules = rules ?? throw new ArgumentNullException(nameof(rules));
        _failed = new bool[rules.Count];
    }

    /// <summary>Evaluate every rule against the sample and log each match.</summary>
    /// <param name="sample">The sample.</param>
    /// <param name="cancellationToken">Unused: a rule is evaluated synchronously.</param>
    public ValueTask WriteAsync(SnmpVariableSample sample, CancellationToken cancellationToken = default)
    {
        Write(sample);
        return ValueTask.CompletedTask;
    }

    /// <summary>The synchronous form.</summary>
    /// <param name="sample">The sample.</param>
    public void Write(SnmpVariableSample sample)
    {
        ArgumentNullException.ThrowIfNull(sample);
        for (int i = 0; i < _rules.Count; i++)
        {
            FathomLogRule rule = _rules[i];
            bool matched;
            // Each rule is judged on its own: a When that throws for this sample -- a text rule asking a number of a
            // string -- is that rule's failure, said once, and neither ends the tap nor silences the rules beside it.
            try { matched = _logger.IsEnabled(rule.Level) && rule.When(sample); }
#pragma warning disable CA1031 // a rule is the configuration's code; whatever it throws is reported, never the tap's end
            catch (Exception failure) when (failure is not OperationCanceledException)
#pragma warning restore CA1031
            {
                if (!_failed[i]) FathomLog.RuleFailed(_logger, failure, rule.Message, sample.Target, sample.Object.Name);
                _failed[i] = true;
                continue;
            }

            if (matched) FathomLog.Rule(_logger, rule.Level, rule.Message, sample.Environment, sample.Scope, sample.Target, sample.Object.Name, sample.Value, sample.At);
        }
    }
}
