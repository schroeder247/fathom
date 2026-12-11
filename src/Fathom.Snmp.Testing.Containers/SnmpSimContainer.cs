// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Net.Sockets;
using System.Text;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Images;
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>snmpsim serving a variable set, in a container: the control.</b> The same variables a Fathom agent serves in
/// process (<c>values.Serve()</c>), answered by an independent implementation of SNMP, so a test that reads both and
/// gets the same answers has tested the code under test, not Fathom's agent.
/// </summary>
/// <remarks>
/// <para>
/// It is an <see cref="ISnmpListener"/>, as a served Fathom agent is, so one test body takes either:
/// <c>listener.Target</c> reaches it with its community. snmpsim (<see href="https://github.com/lextudio/snmpsim"/>)
/// serves the set as a <c>.snmprec</c> recording, the format <see cref="SnmpRecording"/> reads and writes, and answers
/// SNMPv1 and v2c reads, walks and bulk reads; it does not apply a write.
/// </para>
/// <para>
/// The image is built from <c>python:3.13-slim</c> and snmpsim <c>1.3.0</c> the first time it is needed on a machine,
/// named <c>fathom-snmpsim:1.3.0</c>, and kept, so a later run starts in seconds. Starting needs a container engine
/// Testcontainers can reach, and the first build needs PyPI.
/// </para>
/// </remarks>
public sealed class SnmpSimContainer : ISnmpListener
{
    private const string Image = "fathom-snmpsim:1.3.0";
    private const string Port = "1161/udp";

    // snmpsim's own pins: cryptography because pysnmp loads it for the USM user snmpsim configures at start, whether or
    // not a test speaks v3 to it.
    private const string Dockerfile = """
        FROM python:3.13-slim
        RUN pip install --no-cache-dir snmpsim==1.3.0 cryptography==51.0.1
        """;

    private readonly string _community;

    private SnmpSimContainer(IContainer container, IPEndPoint endPoint, string community)
    {
        Container = container;
        EndPoint = endPoint;
        _community = community;
    }

    /// <summary>The address its port is published at on this machine.</summary>
    public IPEndPoint EndPoint { get; }

    /// <summary>The target a manager reaches it by: its <see cref="EndPoint"/>, named <c>snmpsim</c>, with its community.</summary>
    public SnmpTarget Target => new() { Name = "snmpsim", EndPoint = EndPoint, Community = _community };

    /// <summary>The container itself, as Testcontainers runs it: its logs, its state, its id.</summary>
    public IContainer Container { get; }

    /// <summary>Start snmpsim serving <paramref name="values"/> to the community <c>public</c>.</summary>
    /// <param name="values">What it serves: a set written by hand, or a recording (<see cref="SnmpRecording.LoadSnmprec(string, SnmpMib?)"/>).</param>
    /// <param name="cancellationToken">A cancellation token, which stops the image build and the start.</param>
    /// <returns>The container, answering.</returns>
    public static Task<SnmpSimContainer> StartAsync(SnmpVariableSet values, CancellationToken cancellationToken = default)
        => StartAsync(values, "public", cancellationToken);

    /// <summary>Start snmpsim serving <paramref name="values"/> to <paramref name="community"/>.</summary>
    /// <param name="values">What it serves: a set written by hand, or a recording (<see cref="SnmpRecording.LoadSnmprec(string, SnmpMib?)"/>).</param>
    /// <param name="community">The community it answers. snmpsim takes a recording's community from its file name, so it cannot name a folder.</param>
    /// <param name="cancellationToken">A cancellation token, which stops the image build and the start.</param>
    /// <returns>The container, answering.</returns>
    /// <exception cref="ArgumentException"><paramref name="community"/> is empty, or holds a character a file name cannot.</exception>
    public static async Task<SnmpSimContainer> StartAsync(SnmpVariableSet values, string community, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentException.ThrowIfNullOrEmpty(community);
        if (community.IndexOfAny(['/', '\\', '\0']) >= 0 || community is "." or "..")
            throw new ArgumentException($"snmpsim names a recording's community by its file name, and '{community}' cannot be one", nameof(community));

        using var recording = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        values.WriteSnmprec(recording);

        await BuildImageAsync(cancellationToken).ConfigureAwait(false);
        IContainer container = new ContainerBuilder(Image)
            .WithPortBinding(Port, true)
            .WithResourceMapping(Encoding.UTF8.GetBytes(recording.ToString()), FilePath.Of($"/data/{community}.snmprec"))
            .WithCommand("snmpsim-command-responder", "--data-dir=/data", "--agent-udpv4-endpoint=0.0.0.0:1161", "--process-user=nobody", "--process-group=nogroup")
            .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Listening at UDP/IPv4 endpoint"))
            .Build();
        try
        {
            await container.StartAsync(cancellationToken).ConfigureAwait(false);
            IPAddress address = IPAddress.TryParse(container.Hostname, out IPAddress? literal)
                ? literal
                : (await Dns.GetHostAddressesAsync(container.Hostname, AddressFamily.InterNetwork, cancellationToken).ConfigureAwait(false))[0];
            return new SnmpSimContainer(container, new IPEndPoint(address, container.GetMappedPublicPort(Port)), community);
        }
        catch
        {
            await container.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Build the image when this machine does not have it yet, and keep it.</summary>
    private static async Task BuildImageAsync(CancellationToken cancellationToken)
    {
        DirectoryInfo context = Directory.CreateTempSubdirectory("fathom-snmpsim-");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(context.FullName, "Dockerfile"), Dockerfile, cancellationToken).ConfigureAwait(false);
            IFutureDockerImage image = new ImageFromDockerfileBuilder()
                .WithDockerfileDirectory(context.FullName)
                .WithName(Image)
                .WithImageBuildPolicy(PullPolicy.Missing)
                .WithCleanUp(false)
                .Build();
            await image.CreateAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            context.Delete(recursive: true);
        }
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync() => Container.DisposeAsync();

    /// <inheritdoc/>
    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();
}
