// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using Microsoft.ML;
using Microsoft.ML.Data;
using Microsoft.ML.Transforms.TimeSeries;

namespace Fathom;

/// <summary>A measurement ML.NET judged out of the ordinary for its series: a spike, or a change of level.</summary>
/// <param name="Measurement">The measurement.</param>
/// <param name="Score">How far from expected, as the detector scores it.</param>
/// <param name="PValue">How unlikely under the series so far; small is anomalous.</param>
/// <param name="Kind">What kind of anomaly: <c>spike</c> or <c>change</c>.</param>
public sealed record FathomAnomaly(FathomMeasurement Measurement, double Score, double PValue, string Kind)
{
    /// <inheritdoc/>
    public override string ToString() => $"{Kind} at {Measurement} (p = {PValue:0.####})";
}

/// <summary>How sensitive a detector is.</summary>
/// <param name="Confidence">The confidence, 0–100, above which a point is reported; 95 by default.</param>
/// <param name="History">How many points of a series the detector keeps as its idea of normal; 30 by default.</param>
public sealed record FathomAnomalyOptions(double Confidence = 95, int History = 30);

/// <summary>
/// <b>Anomalies in the stream, per series, as it flows.</b> ML.NET's IID spike and change-point detectors
/// (<c>DetectIidSpike</c>, <c>DetectIidChangePoint</c>), one engine per series, fed point by point through
/// a <see cref="TimeSeriesPredictionEngine{TSrc, TDst}"/> — so a stream of any length is scored in constant
/// memory, and a replay from the store scores exactly as the live plane did.
/// </summary>
public static class FathomAnomalies
{
    /// <summary>The spikes in a stream of measurements: points that stand out from their series.</summary>
    /// <param name="measurements">The stream — <c>plane.Measurements()</c>, <c>plane.Rates()</c>, a replay.</param>
    /// <param name="options">How sensitive.</param>
    public static IAsyncEnumerable<FathomAnomaly> Spikes(this IAsyncEnumerable<FathomMeasurement> measurements, FathomAnomalyOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(measurements);
        return DetectAsync(measurements, options ?? new(), "spike");
    }

    /// <summary>The changes of level in a stream of measurements: points after which a series is different.</summary>
    /// <param name="measurements">The stream.</param>
    /// <param name="options">How sensitive.</param>
    public static IAsyncEnumerable<FathomAnomaly> ChangePoints(this IAsyncEnumerable<FathomMeasurement> measurements, FathomAnomalyOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(measurements);
        return DetectAsync(measurements, options ?? new(), "change");
    }

    private static async IAsyncEnumerable<FathomAnomaly> DetectAsync(IAsyncEnumerable<FathomMeasurement> measurements, FathomAnomalyOptions options, string kind, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var context = new MLContext(seed: 0);
        var engines = new Dictionary<string, TimeSeriesPredictionEngine<Point, Scored>>(StringComparer.Ordinal);
        try
        {
            await foreach (FathomMeasurement m in measurements.WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                if (!engines.TryGetValue(m.Series, out TimeSeriesPredictionEngine<Point, Scored>? engine))
                {
                    // Fitted on nothing: the IID detectors learn their idea of normal from the points they are
                    // fed, which is what a live series is.
                    IDataView empty = context.Data.LoadFromEnumerable(Array.Empty<Point>());
                    ITransformer model = kind == "spike"
                        ? context.Transforms.DetectIidSpike(nameof(Scored.Prediction), nameof(Point.Value), options.Confidence, options.History).Fit(empty)
                        : context.Transforms.DetectIidChangePoint(nameof(Scored.Prediction), nameof(Point.Value), options.Confidence, options.History).Fit(empty);
                    engines[m.Series] = engine = model.CreateTimeSeriesEngine<Point, Scored>(context);
                }

                Scored scored = engine.Predict(new Point { Value = (float)m.Value });
                // The vector is [alert, score, p-value] for both detectors (a change point adds a martingale value after).
                if (scored.Prediction is { Length: >= 3 } prediction && prediction[0] == 1)
                    yield return new FathomAnomaly(m, prediction[1], prediction[2], kind);
            }
        }
        finally
        {
            foreach (TimeSeriesPredictionEngine<Point, Scored> engine in engines.Values) engine.Dispose();
        }
    }

    private sealed class Point
    {
        public float Value { get; set; }
    }

    private sealed class Scored
    {
        [VectorType(4)]
        public double[] Prediction { get; set; } = [];
    }
}

/// <summary>
/// The <c>spikes</c> sink: <c>Sinks: { odd: { Kind: spikes, Where: …, Settings: { Confidence: 99, History: 60, Rates: true, Level: Warning } } }</c>
/// — every spike in the samples the plane admits, logged with its series, score and p-value. <c>Rates: true</c>
/// scores counters as rates rather than as the counts they are.
/// </summary>
public sealed partial class FathomSpikeSink : IFathomSink, IFathomSinkKind
{
    private readonly ILogger _logger;
    private readonly LogLevel _level;
    private readonly bool _rates;
    private readonly FathomAnomalyOptions _options;

    /// <summary>Create the sink, as the container does from the configuration.</summary>
    /// <param name="name">The sink's name in the configuration — its logger's category.</param>
    /// <param name="options">Its options: <c>Confidence</c>, <c>History</c>, <c>Rates</c>, <c>Level</c>.</param>
    /// <param name="loggers">Where to log; silent when the host has no logging.</param>
    public FathomSpikeSink(string name, FathomSinkOptions options, ILoggerFactory? loggers = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _logger = (loggers ?? Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance).CreateLogger(FathomLogKind.Category(FathomLogKind.Rules, name));
        _level = options.Settings.TryGetValue("Level", out string? level) && Enum.TryParse(level, ignoreCase: true, out LogLevel parsed) ? parsed : LogLevel.Warning;
        _rates = options.Settings.TryGetValue("Rates", out string? rates) && bool.TryParse(rates, out bool asRates) && asRates;
        _options = new FathomAnomalyOptions(
            options.Settings.TryGetValue("Confidence", out string? confidence) && double.TryParse(confidence, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double c) ? c : 95,
            options.Settings.TryGetValue("History", out string? history) && int.TryParse(history, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int h) ? h : 30);
    }

    /// <inheritdoc/>
    public static string Kind => "spikes";

    /// <inheritdoc/>
    public async Task RunAsync(IAsyncEnumerable<SnmpVariableSample> samples, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(samples);
        IAsyncEnumerable<FathomMeasurement> measurements = _rates ? samples.Rates() : samples.Measurements();
        await foreach (FathomAnomaly anomaly in measurements.Spikes(_options).WithCancellation(cancellationToken).ConfigureAwait(false))
            Spike(_logger, _level, anomaly.Measurement.Series, anomaly.Measurement.Value, anomaly.Measurement.Unit, anomaly.Score, anomaly.PValue, anomaly.Measurement.At);
    }

    [LoggerMessage(EventId = 1400, Message = "spike: {Series} = {Value} {Unit} (score {Score:0.##}, p = {PValue:0.####}) at {At}")]
    private static partial void Spike(ILogger logger, LogLevel level, string series, double value, string? unit, double score, double pValue, DateTimeOffset at);
}

/// <summary>Registering the analysis sinks a configuration may name.</summary>
public static class FathomAnalysisServiceCollectionExtensions
{
    /// <summary>The <c>spikes</c> sink kind.</summary>
    /// <param name="services">The services.</param>
    public static Microsoft.Extensions.DependencyInjection.IServiceCollection AddFathomAnalysis(this Microsoft.Extensions.DependencyInjection.IServiceCollection services)
        => services.AddFathomSink<FathomSpikeSink>();
}
