// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Cli.Tests;

/// <summary>
/// <b>A command's telemetry reaches the collector the environment names</b>, and only then: driven through the binary,
/// since the OpenTelemetry SDK reads the process's own variables, against a collector that keeps what it is sent.
/// </summary>
public sealed class TelemetryExportTests
{
    [Fact]
    public async Task A_command_sends_its_spans_and_metrics_to_the_collector_the_environment_names()
    {
        await using ISnmpListener device = SnmpVariableSet.From(
            [new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1"))], SnmpMib.Default).Serve(community: "s3cret-lab");
        using var collector = new Collector();
        using CliProcess fathom = CliProcess.Start(collector.Environment, "get", device.EndPoint.ToString(), "sysName.0", "--community", "s3cret-lab");

        string output = await fathom.OutputText.ReadToEndAsync(TestContext.Current.CancellationToken);
        (int code, string error) = await fathom.ExitAsync();

        Assert.True(code == 0, error);
        Assert.Equal("sysName.0 = core-1", output.Trim());
        Assert.Equal("", error);                                                             // the export is not the command's to talk about
        Assert.Contains("Fathom.Snmp.Core", collector.Sent("/v1/traces"), StringComparison.Ordinal);
        Assert.Contains("Fathom.Snmp.Core", collector.Sent("/v1/metrics"), StringComparison.Ordinal);
        Assert.Contains("fathom", collector.Sent("/v1/traces"), StringComparison.Ordinal);
        Assert.DoesNotContain("s3cret-lab", collector.Everything, StringComparison.Ordinal);
    }

    /// <summary>What stderr is quiet about, because the command's own line says it, is still the collector's to keep.</summary>
    [Fact]
    public async Task A_quiet_commands_log_is_sent_too()
    {
        // A configured target's read that fails is the node's warning (1002), which the command's own line already says.
        using var silent = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        string configuration = Path.Combine(Directory.CreateTempSubdirectory("fathom-cli-otlp-").FullName, "fathom.yaml");
        await File.WriteAllTextAsync(configuration, $"""
            Fathom:
              Environments:
                lab:
                  Targets:
                    dark-1:
                      Address: {silent.Client.LocalEndPoint}
                      Timeout: 100ms
                      Retries: 0
            """, TestContext.Current.CancellationToken);
        using var collector = new Collector();
        using CliProcess fathom = CliProcess.Start(collector.Environment, "get", "dark-1", "sysName.0", "--config", configuration, "--quiet");

        (int code, string error) = await fathom.ExitAsync();

        Assert.NotEqual(0, code);
        Assert.DoesNotContain("Fathom.Reads", error, StringComparison.Ordinal);
        Assert.Contains("Fathom.Reads", collector.Sent("/v1/logs"), StringComparison.Ordinal);
    }

    /// <summary>A collector that is not there costs the command nothing it says or returns.</summary>
    [Fact]
    public async Task A_collector_that_is_not_there_changes_neither_the_answer_nor_the_exit_code()
    {
        await using ISnmpListener device = SnmpVariableSet.From(
            [new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("core-1"))], SnmpMib.Default).Serve();
        Dictionary<string, string?> environment;
        using (var gone = new Collector()) environment = gone.Environment;
        using CliProcess fathom = CliProcess.Start(environment, "get", device.EndPoint.ToString(), "sysName.0");

        string output = await fathom.OutputText.ReadToEndAsync(TestContext.Current.CancellationToken);
        (int code, string error) = await fathom.ExitAsync();

        Assert.True(code == 0, error);
        Assert.Equal("sysName.0 = core-1", output.Trim());
        Assert.Equal("", error);
    }

    /// <summary>An OTLP collector over HTTP that takes everything and answers each request with an empty success.</summary>
    private sealed class Collector : IDisposable
    {
        private readonly HttpListener _http = new();
        private readonly ConcurrentQueue<(string Path, string Body)> _sent = new();

        public Collector()
        {
            // HttpListener takes no port 0: the platform picks a free one, and the listener is given it.
            using var free = new TcpListener(IPAddress.Loopback, 0);
            free.Start();
            Address = $"http://127.0.0.1:{((IPEndPoint)free.LocalEndpoint).Port}";
            free.Stop();
            _http.Prefixes.Add(Address + "/");
            _http.Start();
            _ = TakeAsync();
        }

        private string Address { get; }

        public Dictionary<string, string?> Environment => new() { ["OTEL_EXPORTER_OTLP_ENDPOINT"] = Address, ["OTEL_EXPORTER_OTLP_PROTOCOL"] = "http/protobuf" };

        /// <summary>Everything sent to one signal's path. Protobuf carries text as UTF-8, so a name is found as it is.</summary>
        public string Sent(string path) => string.Concat(_sent.Where(request => request.Path == path).Select(request => request.Body));

        public string Everything => string.Concat(_sent.Select(request => request.Body));

        private async Task TakeAsync()
        {
            try
            {
                while (true)
                {
                    HttpListenerContext request = await _http.GetContextAsync();
                    using var body = new MemoryStream();
                    await request.Request.InputStream.CopyToAsync(body);
                    _sent.Enqueue((request.Request.Url!.AbsolutePath, Encoding.UTF8.GetString(body.ToArray())));
                    request.Response.ContentType = "application/x-protobuf";
                    request.Response.Close();
                }
            }
            catch (Exception closed) when (closed is HttpListenerException or ObjectDisposedException)
            {
                // The test is over.
            }
        }

        public void Dispose() => _http.Close();
    }
}
