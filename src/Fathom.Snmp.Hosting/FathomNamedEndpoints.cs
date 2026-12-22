// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Runtime.CompilerServices;
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>The agent a name means, as a listener that follows it</b>: what <c>[FromKeyedServices("sim")] ISnmpListener</c>
/// injects. The factory closes an agent whose words changed and binds it again, so the container holds this view and
/// not the first listener: every question is put to the one bound now (design review DI-03).
/// </summary>
/// <remarks>
/// The view owns nothing: the factory binds and closes the agent with the configuration and the container, so disposing
/// the view ends nothing, as disposing an injected channel does not. Safe from any thread.
/// </remarks>
internal sealed class FathomNamedListener : ISnmpListener
{
    private readonly ISnmpAgentHostFactory _factory;
    private readonly string _name;

    private FathomNamedListener(ISnmpAgentHostFactory factory, string name) => (_factory, _name) = (factory, name);

    /// <summary>The view of <paramref name="name"/>, bound once now so an unknown name fails at resolution.</summary>
    internal static FathomNamedListener Following(ISnmpAgentHostFactory factory, string name)
    {
        _ = factory.Create(name);
        return new FathomNamedListener(factory, name);
    }

    /// <inheritdoc/>
    public IPEndPoint EndPoint => _factory.Create(_name).EndPoint;

    /// <inheritdoc/>
    public SnmpTarget Target => _factory.Create(_name).Target;

    /// <inheritdoc/>
    public void Dispose() { }

    /// <inheritdoc/>
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>
/// <b>The receiver a name means, as a stream that follows it</b>: what
/// <c>[FromKeyedServices("traps")] ISnmpNotificationReceiver</c> injects. One <c>await foreach</c> reads the name for
/// as long as the configuration declares it: when a change moves the receiver to another socket the stream carries on
/// from the new one, and it ends when the name is no longer declared or the container closes (design review DI-03).
/// </summary>
/// <remarks>
/// The view owns nothing, so disposing it ends nothing; a reader stops by its cancellation token. Notifications are
/// read by one reader per receiver, as the receiver itself says. Safe from any thread.
/// </remarks>
internal sealed class FathomNamedReceiver : ISnmpNotificationReceiver
{
    private readonly ISnmpNotificationReceiverFactory _factory;
    private readonly string _name;

    private FathomNamedReceiver(ISnmpNotificationReceiverFactory factory, string name) => (_factory, _name) = (factory, name);

    /// <summary>The view of <paramref name="name"/>, opened once now so an unknown name fails at resolution.</summary>
    internal static FathomNamedReceiver Following(ISnmpNotificationReceiverFactory factory, string name)
    {
        _ = factory.Create(name);
        return new FathomNamedReceiver(factory, name);
    }

    /// <inheritdoc/>
    public IPEndPoint EndPoint => _factory.Create(_name).EndPoint;

    /// <inheritdoc/>
    public long DroppedCount => _factory.Create(_name).DroppedCount;

    /// <inheritdoc/>
    public FathomStreamPolicy Policy => _factory.Create(_name).Policy;

    /// <inheritdoc/>
    public IAsyncEnumerator<SnmpNotification> GetAsyncEnumerator(CancellationToken cancellationToken = default)
        => ReadAsync(cancellationToken).GetAsyncEnumerator(cancellationToken);

    private async IAsyncEnumerable<SnmpNotification> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        while (Open() is { } receiver)
        {
            IAsyncEnumerator<SnmpNotification> reading = receiver.GetAsyncEnumerator(cancellationToken);
            await using (reading.ConfigureAwait(false))
            {
                while (true)
                {
                    bool more;
                    try { more = await reading.MoveNextAsync().ConfigureAwait(false); }
                    // A receiver closed under its reader stops it by cancelling; the reader's own token was not what ended it.
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { more = false; }
                    if (!more) break;
                    yield return reading.Current;
                }
            }

            // That receiver closed: the configuration moved the name, and the next one is the factory's to open.
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    // The receiver open under the name now; none once the name is no longer declared or the container has closed.
    private ISnmpNotificationReceiver? Open()
    {
        try { return _factory.Create(_name); }
        catch (Exception gone) when (gone is ObjectDisposedException or InvalidOperationException) { return null; }
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
