// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Runtime.CompilerServices;
using Fathom.Snmp;
using Microsoft.Extensions.Options;

namespace Fathom;

/// <summary>
/// The USM users the configuration graph declares, as a store like any other.
/// </summary>
/// <remarks>
/// <para>
/// This is what makes credentials <b>pluggable rather than special</b>: a deployment that keeps its users in
/// a file, a directory, systemd credentials or the kernel keyring swaps the store and changes nothing else,
/// because everything downstream sees one <see cref="IUsmUserStore"/>. The graph is simply the store you get
/// when the users are declared in configuration.
/// </para>
/// <para>
/// <b>One snapshot per configuration.</b> The store's contract is the same dictionary until the data behind
/// it changes, because a USM engine asks on every inbound datagram and localizes every user again whenever
/// the reference differs — RFC 3414 §2.6's password-to-key, a megabyte hashed per passphrase, on input nobody
/// has authenticated yet. The options monitor already holds one graph until the configuration reloads and
/// builds another when it does, so the snapshot is kept per graph: a rotation in the file is live at the
/// reload, and costs the engine one localization.
/// </para>
/// </remarks>
public sealed class SnmpGraphUsmUserStore : IUsmUserStore
{
    private readonly IOptionsMonitor<FathomConfiguration> _options;
    private readonly FathomSecretReader _secrets;

    // The BCL's "a value that belongs to an instance": one entry per graph the monitor has handed out, made
    // once however many readers ask at the same moment, and collected with its graph after a reload.
    private readonly ConditionalWeakTable<FathomConfiguration, IReadOnlyDictionary<string, UsmUser>> _users = [];

    /// <summary>Read users from the graph.</summary>
    /// <param name="options">The graph to read.</param>
    /// <param name="secrets">What opens an <c>enc.v1.</c> passphrase or key; without one, such a user is refused.</param>
    public SnmpGraphUsmUserStore(IOptionsMonitor<FathomConfiguration> options, IFathomSecretProtector? secrets = null)
        : this(options, FathomSecretReader.Over(secrets)) { }

    internal SnmpGraphUsmUserStore(IOptionsMonitor<FathomConfiguration> options, FathomSecretReader secrets)
        => (_options, _secrets) = (options ?? throw new ArgumentNullException(nameof(options)), secrets);

    /// <inheritdoc/>
    public IReadOnlyDictionary<string, UsmUser> GetUsers()
        => _users.GetValue(_options.CurrentValue, graph => FathomSettlement.Users(graph.Security, _secrets.For(graph)));
}
