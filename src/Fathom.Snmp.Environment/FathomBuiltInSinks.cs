// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Fathom.Snmp;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Polly;
using Polly.Retry;

namespace Fathom;

/// <summary>
/// <b>A sink that takes alerts, not samples</b>: what the rules of the watches that name it raise and clear. One fed samples
/// all the same — <c>sink.RunAsync(plane.Where(…))</c> in code — takes each as an alert of its own.
/// </summary>
public interface IFathomAlertSink : IFathomSink
{
    /// <summary>Take the alerts, until the stream ends or the token stops it.</summary>
    /// <param name="alerts">The alerts.</param>
    /// <param name="cancellationToken">Stops the sink.</param>
    Task RunAsync(IAsyncEnumerable<FathomAlert> alerts, CancellationToken cancellationToken);

    /// <inheritdoc/>
    Task IFathomSink.RunAsync(IAsyncEnumerable<SnmpVariableSample> samples, CancellationToken cancellationToken)
        => RunAsync(samples.Alerts(new FathomLogRule(static _ => true, LogLevel.Information, string.Empty) { Repeat = TimeSpan.Zero }), cancellationToken);
}

/// <summary>
/// <b>The <c>file</c> sink: every sample as a line of JSON</b>, for simple history and for a tool that reads files.
/// <c>Settings: { Path }</c> says where; a <c>{date}</c> in it is the sample's day, so each day is a file of its own.
/// </summary>
public sealed class FathomFileSink : IFathomSink, IFathomSinkKind
{
    private readonly string _path;

    /// <summary>Create the sink, as the container does from the config.</summary>
    /// <param name="name">The sink's name in the config.</param>
    /// <param name="options">Its options; <c>Settings: { Path }</c> is read.</param>
    /// <exception cref="InvalidOperationException">The options name no path.</exception>
    public FathomFileSink(string name, FathomSinkOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _path = options.Settings.TryGetValue("Path", out string? path) && !string.IsNullOrWhiteSpace(path)
            ? Path.GetFullPath(path)
            : throw new InvalidOperationException($"Fathom:Sinks:{name}:Settings:Path is missing: a file sink needs the file to write, such as history-{{date}}.jsonl");
    }

    /// <inheritdoc/>
    public static string Kind => "file";

    /// <inheritdoc/>
    public async Task RunAsync(IAsyncEnumerable<SnmpVariableSample> samples, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(samples);
        IAsyncEnumerator<SnmpVariableSample> reading = samples.GetAsyncEnumerator(cancellationToken);
        await using (reading.ConfigureAwait(false))
        {
            bool more = await reading.MoveNextAsync().ConfigureAwait(false);
            while (more)
            {
                string path = PathOf(reading.Current);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                // Shared, so a tool may read or rotate it while it is written.
                var file = new FileStream(path, new FileStreamOptions { Mode = FileMode.Append, Access = FileAccess.Write, Share = FileShare.ReadWrite | FileShare.Delete, BufferSize = 1 << 16 });
                await using (file.ConfigureAwait(false))
                {
                    do
                    {
                        file.Write(Line(reading.Current));
                        // Written through whenever nothing more is waiting: the file is whole between polls, and a poll is one write.
                        ValueTask<bool> next = reading.MoveNextAsync();
                        if (!next.IsCompleted) await file.FlushAsync(CancellationToken.None).ConfigureAwait(false);
                        more = await next.ConfigureAwait(false);
                    }
                    while (more && PathOf(reading.Current) == path);
                }
            }
        }
    }

    private string PathOf(SnmpVariableSample sample)
        => _path.Replace("{date}", sample.At.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase);

    private static ReadOnlySpan<byte> Line(SnmpVariableSample sample)
    {
        var line = new System.Buffers.ArrayBufferWriter<byte>(256);
        using (var json = new Utf8JsonWriter(line, FathomWebhookSink.Readable))
        {
            json.WriteStartObject();
            json.WriteString("at", sample.At);
            if (sample.Environment is { } environment) json.WriteString("environment", environment);
            if (sample.Scope is { } scope) json.WriteString("scope", scope);
            if (sample.Target is { } target) json.WriteString("target", target);
            json.WriteString("object", sample.Object.Name);
            if (sample.Failure is { } failure) json.WriteString("error", failure.Message);
            else
            {
                // A number stays one; the label the MIB gives it goes beside it.
                string text = sample.Text;
                if (sample.Value.Type is not SmiType.OctetString && sample.Value.TryGetInt64(out long number))
                {
                    json.WriteNumber("value", number);
                    if (text != number.ToString(CultureInfo.InvariantCulture)) json.WriteString("text", text);
                }
                else if (sample.Value.Type is not SmiType.OctetString && sample.Value.TryGetUInt64(out ulong large)) json.WriteNumber("value", large);
                else json.WriteString("value", text);
                if (sample.Rate is { } rate) json.WriteNumber("rate", rate);
            }

            json.WriteEndObject();
        }

        "\n"u8.CopyTo(line.GetSpan(1));
        line.Advance(1);
        return line.WrittenSpan;
    }
}

/// <summary>
/// <b>The <c>webhook</c> sink: every alert as an HTTP POST</b>, to chat, a pager or a script of your own.
/// <c>Settings: { Url }</c> says where. The body is JSON whose <c>text</c> is the alert as one line, which is what Slack and
/// Mattermost read; <c>Settings: { Body }</c> is the body for anything else, with <c>{text}</c> and the other fields in braces
/// where they go. <c>Settings: { Authorization }</c> is sent as that header.
/// </summary>
/// <remarks>
/// Alerts are sent one at a time, in order. One the receiver does not take is tried again for about half a minute, then given
/// up and logged (1056); the ones after it are still sent. The address is a secret for most receivers, so the log says only
/// its host.
/// </remarks>
public sealed partial class FathomWebhookSink : IFathomAlertSink, IFathomSinkKind
{
    // JSON for a file or a request body, never for a page: a + and a quote are written as they are, and a person can read it.
    internal static readonly JsonWriterOptions Readable = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly string _name;
    private readonly Uri _url;
    private readonly string? _authorization;
    private readonly string? _body;
    private readonly ILogger _logger;
    private readonly ResiliencePipeline _delivery;

    /// <summary>Create the sink, as the container does from the config.</summary>
    /// <param name="name">The sink's name in the config.</param>
    /// <param name="options">Its options; <c>Url</c>, <c>Body</c> and <c>Authorization</c> of its settings are read.</param>
    /// <param name="loggers">Where a delivery that failed is said.</param>
    /// <param name="clock">What the retries are timed by; the system's when not given.</param>
    /// <exception cref="InvalidOperationException">The options name no address, or a body that is not JSON.</exception>
    public FathomWebhookSink(string name, FathomSinkOptions options, ILoggerFactory? loggers = null, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _name = name;
        string? said = options.Settings.TryGetValue("Url", out string? url) ? url : null;
        // Not repeated in the refusal: an address that is a secret is one mistyped too.
        _url = Uri.TryCreate(said, UriKind.Absolute, out Uri? address) && (address.Scheme == Uri.UriSchemeHttps || address.Scheme == Uri.UriSchemeHttp)
            ? address
            : throw new InvalidOperationException($"Fathom:Sinks:{name}:Settings:Url {(string.IsNullOrEmpty(said) ? "is missing" : "is not an address")}: a webhook sink needs the http or https address to post to");
        _authorization = options.Settings.TryGetValue("Authorization", out string? authorization) && authorization.Length > 0 ? authorization : null;
        if (options.Settings.TryGetValue("Body", out string? body) && body.Length > 0)
        {
            _body = body;
            try { JsonDocument.Parse(Filled(body, static _ => "x")).Dispose(); }
            catch (JsonException failed) { throw new InvalidOperationException($"Fathom:Sinks:{name}:Settings:Body is not JSON: {failed.Message}", failed); }
        }

        _logger = (loggers ?? NullLoggerFactory.Instance).CreateLogger(FathomLogKind.Category(FathomLogKind.Rules, name));
        _delivery = new ResiliencePipelineBuilder { TimeProvider = clock ?? TimeProvider.System }
            .AddRetry(new RetryStrategyOptions
            {
                // What waiting mends: no answer, a server's own error, one that says it is busy. A refusal (404, 401) is said at once.
                ShouldHandle = new PredicateBuilder().Handle<TaskCanceledException>(static late => late.InnerException is TimeoutException)
                    .Handle<HttpRequestException>(static failed => failed.StatusCode is null or >= HttpStatusCode.InternalServerError or HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests),
                MaxRetryAttempts = 4,
                Delay = TimeSpan.FromSeconds(2),
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true,
            }).Build();
    }

    /// <inheritdoc/>
    public static string Kind => "webhook";

    /// <inheritdoc/>
    public async Task RunAsync(IAsyncEnumerable<FathomAlert> alerts, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(alerts);
        // One client for the sink's life, its connections renewed so that a receiver that moves is followed.
        using var connections = new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(2) };
        using var http = new HttpClient(connections) { Timeout = TimeSpan.FromSeconds(10) };
        await foreach (FathomAlert alert in alerts.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            string body = Body(alert);
            try
            {
                await _delivery.ExecuteAsync(async token =>
                {
                    using var post = new HttpRequestMessage(HttpMethod.Post, _url) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
                    if (_authorization is { } authorization) post.Headers.TryAddWithoutValidation("Authorization", authorization);
                    using HttpResponseMessage answer = await http.SendAsync(post, token).ConfigureAwait(false);
                    answer.EnsureSuccessStatusCode();
                }, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception failure) when (failure is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
                FathomLog.AlertUndelivered(_logger, failure, _name, _url.Host, alert.ToString());
            }
        }
    }

    /// <summary>The alert as it is posted.</summary>
    /// <param name="alert">The alert.</param>
    internal string Body(FathomAlert alert)
    {
        SnmpVariableSample sample = alert.Sample;
        (string Name, string? Said)[] fields =
        [
            ("text", alert.ToString()),
            ("state", JsonNamingPolicy.CamelCase.ConvertName(alert.State.ToString())),
            ("level", JsonNamingPolicy.CamelCase.ConvertName(alert.Rule.Level.ToString())),
            ("message", alert.Rule.Message),
            ("environment", sample.Environment),
            ("scope", sample.Scope),
            ("target", sample.Target),
            ("interface", alert.Interface),
            ("object", alert.Rule.PerDevice ? null : sample.Object.Name),
            ("value", sample.Failure?.Message ?? (alert.Rule.PerDevice ? null : sample.Text)),
            ("rate", alert.Rule.PerDevice ? null : sample.Rate?.ToString("0.##", CultureInfo.InvariantCulture)),
            ("since", alert.Since.ToString("O", CultureInfo.InvariantCulture)),
            ("at", sample.At.ToString("O", CultureInfo.InvariantCulture)),
        ];
        if (_body is { } template) return Filled(template, name => fields.FirstOrDefault(field => field.Name == name).Said ?? string.Empty);

        var written = new System.Buffers.ArrayBufferWriter<byte>(512);
        using (var json = new Utf8JsonWriter(written, Readable))
        {
            json.WriteStartObject();
            foreach ((string name, string? said) in fields)
                if (said is not null) json.WriteString(name, said);
            json.WriteEndObject();
        }

        return Encoding.UTF8.GetString(written.WrittenSpan);
    }

    // Each field goes in as JSON writes it, so what a device calls itself cannot end the string it is in.
    private static string Filled(string template, Func<string, string> field)
        => Field().Replace(template, match => JsonEncodedText.Encode(field(match.Groups[1].Value)).ToString());

    [GeneratedRegex(@"\{(text|state|level|message|environment|scope|target|interface|object|value|rate|since|at)\}", RegexOptions.CultureInvariant)]
    private static partial Regex Field();
}
