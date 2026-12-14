// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Snippets.HowTo;

// docfx/articles/how-to/extend-fathom.md: the seams, each replaced by one class and one registration.
internal static class ExtendFathom
{
    #region extend-fathom-capturing-exchange
    public sealed class Capturing(ISnmpExchange inner) : ISnmpExchange
    {
        public async ValueTask<ReadOnlyMemory<byte>> ExchangeAsync(ReadOnlyMemory<byte> request, int requestId, IPEndPoint target, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            Console.WriteLine($"{request.Length} bytes to {target}, request-id {requestId}");
            return await inner.ExchangeAsync(request, requestId, target, timeout, cancellationToken);
        }

        public ValueTask SendAsync(ReadOnlyMemory<byte> datagram, IPEndPoint target, CancellationToken cancellationToken = default) => inner.SendAsync(datagram, target, cancellationToken);

        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }
    #endregion

    public static void RegisterExchange(IServiceCollection services)
    {
        #region extend-fathom-register-exchange
        services.AddSingleton<ISnmpExchange>(_ => new Capturing(new UdpSnmpExchange()));
        services.AddFathom();
        #endregion
    }

    public static void AddToCorpus(IServiceCollection services)
    {
        #region extend-fathom-add-to-corpus
        services.AddSnmpMib(mib => mib.With(MibDirectoryLoader.Load("./vendor-mibs", mib)));
        #endregion
    }

    [ConfigurationExample("extend-fathom-mib-directory")]
    public static FathomConfiguration MibDirectory()
    {
        var services = new ServiceCollection();
        #region extend-fathom-mib-directory
        services.AddMibDirectory("./vendor-mibs");
        #endregion
        return Configured(services);
    }

    // The configuration a container holds, as its options factory builds it. Validation is the host's, at start --
    // and it would refuse ./vendor-mibs on a machine without the directory, which is not what this pair is about.
    private static FathomConfiguration Configured(IServiceCollection services)
    {
        using ServiceProvider provider = services.BuildServiceProvider();
        return new OptionsFactory<FathomConfiguration>(
            provider.GetServices<IConfigureOptions<FathomConfiguration>>(),
            provider.GetServices<IPostConfigureOptions<FathomConfiguration>>()).Create(Options.DefaultName);
    }

    #region extend-fathom-console-sink
    public sealed class ConsoleSink : IFathomSampleSink
    {
        public ValueTask WriteAsync(SnmpVariableSample sample, CancellationToken cancellationToken = default)
        {
            Console.WriteLine($"{sample.At:HH:mm:ss} {sample.Target} {sample}");
            return ValueTask.CompletedTask;
        }
    }
    #endregion

    public static async Task FeedSinkAsync(FathomContext context, CancellationToken stoppingToken)
    {
        #region extend-fathom-feed-sink
        await new ConsoleSink().WriteAsync(context.Plane!, stoppingToken);
        #endregion
    }

    // The page shows this type with its body elided (`=> ...;`): the format is the reader's to write. This
    // stand-in only lets the export below compile.
    public sealed class DatadogProfileExporter(string name) : ISnmpTemplateExporter
    {
        public string Format => "datadog";
        public string FileExtension => ".yaml";
        public string Export(SnmpVariableSet data, SnmpMib mib) => $"# {name}: {data.Count} variable(s)\n";
    }

    public static async Task<string> ExportAsync(ISnmpChannel channel, SnmpMib mib)
    {
        #region extend-fathom-export
        string profile = new DatadogProfileExporter("core-1").Export(await channel.SnapshotAsync("1.3.6.1.2.1"), mib);
        #endregion
        return profile;
    }
}
