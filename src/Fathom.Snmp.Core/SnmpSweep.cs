// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using Fathom.Snmp;

namespace Fathom;

/// <summary>A device that answered a sweep, by the name a config would give it.</summary>
/// <param name="Name">The host part of its <c>sysName</c>; its address when it has none, or when another device has that name.</param>
/// <param name="Address">Where it was asked, as it was given.</param>
/// <param name="SysName">What it calls itself, whole.</param>
/// <param name="UpTime">How long its agent has run.</param>
/// <param name="RoundTrip">How long the answer took.</param>
public sealed record SnmpFoundDevice(string Name, string Address, string? SysName, TimeSpan? UpTime, TimeSpan? RoundTrip);

/// <summary>
/// <b>Who answers?</b> Every address asked for its name at once, and the ones that answered. Silence is not a failure here:
/// most of a network is empty, and a device that keeps another community answers nobody who asks with this one.
/// </summary>
/// <remarks>
/// This is a network scan: every address is sent a request, and with v1 or v2c the community is in it in clear text. Scan
/// only networks you are responsible for.
/// </remarks>
public static class SnmpSweep
{
    /// <summary>How long a sweep waits for one address when nobody says: long enough for a branch office, short enough for the empty ones.</summary>
    public static TimeSpan DefaultTimeout { get; } = TimeSpan.FromSeconds(1);

    /// <summary>How many addresses are asked at once.</summary>
    public const int AtOnce = 128;

    /// <summary>Ask each target, and give back the ones that answered, in the order given and named for a config.</summary>
    /// <param name="targets">Whom to ask, each named by its address, with the community or the user to ask as.</param>
    /// <param name="channels">The container's factory.</param>
    /// <param name="taken">Names the config already has: a device that calls itself one of them is named by its address.</param>
    /// <param name="cancellationToken">Ends the sweep.</param>
    public static async Task<IReadOnlyList<SnmpFoundDevice>> SweepAsync(IReadOnlyList<SnmpTarget> targets, ISnmpChannelFactory channels, IEnumerable<string>? taken = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(channels);
        var answers = new SnmpTargetProbe?[targets.Count];
        await Parallel.ForAsync(0, targets.Count, new ParallelOptions { MaxDegreeOfParallelism = AtOnce, CancellationToken = cancellationToken }, async (i, stop) =>
            answers[i] = await SnmpProbe.AskAsync(targets[i], channels, stop).ConfigureAwait(false)).ConfigureAwait(false);

        var names = new HashSet<string>(taken ?? [], StringComparer.OrdinalIgnoreCase);
        var found = new List<SnmpFoundDevice>();
        foreach (SnmpTargetProbe answer in answers.OfType<SnmpTargetProbe>().Where(answer => answer.Answers))
        {
            string? own = HostOf(answer.SysName);
            string name = own is not null && names.Add(own) ? own : answer.Target;
            found.Add(new SnmpFoundDevice(name, answer.Target, answer.SysName, answer.UpTime, answer.RoundTrip));
        }

        return found;
    }

    /// <summary>The addresses a network holds, or the one an address is.</summary>
    /// <param name="word">A network (<c>10.0.0.0/24</c>), an address or a host name.</param>
    /// <param name="network">Whether it is a network, whose empty addresses are nobody's fault.</param>
    /// <exception cref="FormatException">It is neither.</exception>
    public static IEnumerable<string> Addresses(string word, out bool network)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(word);
        network = SnmpNetworkEndpoints.TryParse(word, out IPNetwork swept);
        if (network) return SnmpNetworkEndpoints.Hosts(swept).Select(address => address.ToString());
        if (word.Contains('/', StringComparison.Ordinal)) throw new FormatException($"'{word}' is not an address or an IPv4 network such as 10.0.0.0/24 (its host bits must be zero)");
        _ = SnmpAddress.Parse(word);                                                            // refused here, where it was written
        return [word];
    }

    // The host's own label: a config names a device as people do, and the domain is the same for all of them. What a name in
    // a config cannot hold -- the ':' and '/' of its paths, a control character -- makes it no name.
    private static string? HostOf(string? sysName)
    {
        string? own = sysName?.Trim();
        if (string.IsNullOrEmpty(own)) return null;
        if (!IPAddress.TryParse(own, out _) && own.IndexOf('.', StringComparison.Ordinal) is > 0 and int dot) own = own[..dot];
        return own.All(letter => char.IsAsciiLetterOrDigit(letter) || letter is '-' or '_' or '.' or ' ') ? own : null;
    }
}
