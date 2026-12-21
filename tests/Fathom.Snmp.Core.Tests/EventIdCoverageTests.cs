// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>An event id is a promise to an operator, and a promise nothing checks is a comment.</b>
/// <c>tests/Directory.Build.props</c> references <c>Microsoft.Extensions.Diagnostics.Testing</c> with the
/// justification "FakeLogger/FakeLogCollector: <em>every failure path asserts its event id</em> (general
/// VIII.3)". This is that justification, stated as a rule: every <c>Warning</c> and <c>Error</c> the SDK can
/// log is driven by some test and asserted by its id.
/// <para>
/// This matters more than the tidiness of it. A failure-path log line is the only evidence an operator gets
/// that Fathom declined to do something — a poll that stopped, a datagram refused, a credential rejected.
/// <c>DesignConformanceTests</c> already pins that the ids are <i>unique</i> and that the catalogue in
/// <c>docs/EVENT-IDS.md</c> <i>matches the attributes</i>; both are true and neither says any line is ever
/// emitted. An id can be renumbered, a level downgraded to <c>Debug</c>, or the call site deleted outright,
/// and all three existing rules stay green.
/// </para>
/// <para>
/// The paths themselves are driven in <see cref="FailurePathLogTests"/> (the datagram surfaces),
/// <see cref="ConfigurationFailurePathLogTests"/> (the composed tree) and <see cref="V3FailurePathLogTests"/>
/// (USM), each against the real object rather than by calling the log method — an assertion on an id only a
/// test can reach would satisfy the counting and prove nothing.
/// </para>
/// <para>
/// Defect id H32 (September 2026 review). This is the H3 shape — a green test standing in front of
/// something unexercised — applied to the diagnostics surface.
/// </para>
/// </summary>
public sealed partial class EventIdCoverageTests
{
    private const BindingFlags Declared =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    /// <summary>
    /// A log line an operator is meant to act on. <c>Critical</c> is included for completeness though the
    /// SDK declares none; the three methods that take <c>LogLevel</c> as a parameter report <c>None</c> here
    /// and are deliberately out of scope — their level is the caller's, so the rule cannot be stated by
    /// reflection alone.
    /// </summary>
    private static bool IsFailurePath(LogLevel level) =>
        level is LogLevel.Warning or LogLevel.Error or LogLevel.Critical;

    /// <summary>
    /// Every failure path in the surface the rendered catalogue covers, read through the same call
    /// (<see cref="DesignConformanceTests.LoggingAssemblies"/>), so this rule and that one see one surface.
    /// </summary>
    private static IEnumerable<(int Id, string Where, LogLevel Level)> FailurePaths() =>
        from assembly in DesignConformanceTests.LoggingAssemblies()
        from type in assembly.GetTypes()
        from method in type.GetMethods(Declared)
        let attribute = method.GetCustomAttribute<LoggerMessageAttribute>()
        where attribute is not null && IsFailurePath(attribute.Level)
        select (attribute.EventId, $"{type.Name}.{method.Name}", attribute.Level);

    /// <summary>
    /// Every id any test compares a <c>FakeLogRecord</c> against. The suite's established idiom is
    /// <c>record.Id.Id == 1010</c>, so that is what this reads — source text rather than reflection, because
    /// the question is which assertions <i>exist</i>, which no compiled artifact records.
    /// </summary>
    private static HashSet<int> AssertedIds()
    {
        var found = new HashSet<int>();
        foreach (string file in Directory.EnumerateFiles(Path.Combine(Repository.Root, "tests"), "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                || file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                continue;

            foreach (Match match in IdComparison().Matches(File.ReadAllText(file)))
                found.Add(int.Parse(match.Groups[1].ValueSpan, provider: null));
        }
        return found;
    }

    [GeneratedRegex(@"\.Id\.Id\s*==\s*(\d+)")]
    private static partial Regex IdComparison();

    /// <summary>
    /// A failure path no test in this process can produce, and why. Three things keep the list from becoming
    /// a place to hide a defect: every entry must still be a declared failure path, no entry may also be
    /// asserted, and each must say what would have to change for it to be drivable. Adding an id here is a
    /// reviewable act, not a way to make a rule pass.
    /// </summary>
    private readonly record struct Guard(int Id, string Why);

    /// <summary>
    /// The five, each a <c>catch</c> around something the process cannot make fail from inside itself.
    /// </summary>
    private static readonly Guard[] Guards =
    [
        new(1304, "a SocketException from ReceiveFromAsync on an unconnected UDP socket. The one an SNMP "
                + "manager routinely meets is WSAECONNRESET, which SnmpSockets.Datagram switches off with "
                + "SIO_UDP_CONNRESET; what is left is the host losing the interface underneath the socket, "
                + "which no in-process test can arrange. Drivable the day the substrate takes an injectable "
                + "socket seam."),
        new(1613, "the agent's side of 1304: a SocketException from ReceiveFromAsync on a listener's unconnected "
                + "UDP socket, WSAECONNRESET switched off by SnmpSockets.Datagram as there; what is left is the host "
                + "losing the interface underneath the socket, which no in-process test can arrange."),
        new(1504, "a SocketException acknowledging an inform. The reply goes to the address the inform came "
                + "from, so producing one means sending an inform from an address the acknowledgement cannot "
                + "reach — a forged source address, which needs a raw socket and privileges a test must not "
                + "have."),
        new(1035, "a re-route that throws when a policy's hold lifts. RerouteAsync replaces each observation's polls, "
                + "and a poll that cannot start is that poll's failure, said where it is read; the re-route itself fails "
                + "only on a defect in the tree. The catch keeps such a defect from vanishing on a timer thread, as it "
                + "used to. Drivable the day the plane takes an injectable route seam."),
        new(1036, "an identify pass that fails as a whole. Every read a pass makes goes through the tree, which turns "
                + "any exception from a device -- a decorator that throws, a socket that fails -- into that device's "
                + "failure (1021, asserted); a pass fails as a whole only on a defect in the tree itself. The catch "
                + "keeps the cadence alive past one. Drivable the day the hosted identify takes an injectable pass."),
        new(1814, "a SocketException from accepting an AgentX connection. Accept fails only when the host loses the "
                + "listening socket underneath it -- the interface goes, the descriptor table is full -- and stopping the "
                + "master, the one way a test can end the accept, is the cancellation the loop treats as a stop, not a failure."),
        new(1622, "a SocketException from accepting a TLS or TCP connection: 1814's case on the SNMP stream listener. Accept "
                + "fails when the descriptor table is full (EMFILE) or the host loses the listening socket; a test cannot fill "
                + "its own process's table without failing every other test beside it, and stopping the listener is the "
                + "cancellation the loop treats as a stop. The admission deadline and the connection cap that keep it from "
                + "filling are asserted (TcpTransportTests, TlsTransportTests)."),
        new(1818, "an exception from handling an administrative AgentX PDU. Every PDU the codec can decode is handled by "
                + "the registry under its own validation, which answers an error rather than throwing; the catch stands in "
                + "front of a future defect so that one PDU is answered processingError and the session survives it."),
        new(2003, "a parser that throws. SmiParser is total by construction — every conversion in it is a "
                + "Try* and it contains no throw — so this catch stands in front of a future defect rather "
                + "than a reachable input. Kept because a latent parser bug must degrade one module to a "
                + "diagnostic rather than fail a whole corpus import."),
    ];

    /// <summary>
    /// <b>H32.</b> Every <c>Warning</c> and <c>Error</c> the SDK can log is asserted by some test, bar the
    /// declared guards. Stated over the whole suite rather than per project, because the assertion may
    /// reasonably live wherever the behaviour is exercised.
    /// </summary>
    [Fact]
    public void Every_failure_path_the_sdk_logs_is_asserted_by_some_test()
    {
        (int Id, string Where, LogLevel Level)[] paths = [.. FailurePaths().OrderBy(p => p.Id)];
        Assert.NotEmpty(paths);             // the reflection found the surface

        HashSet<int> asserted = AssertedIds();
        Assert.NotEmpty(asserted);          // and the source scan found the idiom — neither half is silent

        HashSet<int> guarded = [.. Guards.Select(guard => guard.Id)];
        string[] unobserved =
        [
            .. paths.Where(p => !asserted.Contains(p.Id) && !guarded.Contains(p.Id))
                    .Select(p => $"{p.Id} {p.Level} {p.Where}"),
        ];

        Assert.Empty(unobserved);
    }

    /// <summary>
    /// A guard names a path that still exists. Without this, renumbering or deleting a guarded log method
    /// leaves an entry standing for nothing, and the next one added would be excused by it.
    /// </summary>
    [Fact]
    public void Every_declared_guard_is_still_a_failure_path_the_sdk_declares()
    {
        HashSet<int> declared = [.. FailurePaths().Select(p => p.Id)];

        Assert.Empty(Guards.Where(guard => !declared.Contains(guard.Id)).Select(guard => guard.Id));
    }

    /// <summary>
    /// A guard is undrivable, so nothing drives it. A path that became reachable — a seam opened, a platform
    /// added — leaves the list on the day a test asserts it, rather than sitting there excusing itself.
    /// </summary>
    [Fact]
    public void No_declared_guard_is_asserted_after_all()
    {
        HashSet<int> asserted = AssertedIds();

        Assert.Empty(Guards.Where(guard => asserted.Contains(guard.Id)).Select(guard => guard.Id));
    }

    /// <summary>A guard says what would have to change for it to be drivable; a bare id excuses nothing.</summary>
    [Fact]
    public void Every_declared_guard_says_why_it_cannot_be_driven()
        => Assert.Empty(Guards.Where(guard => guard.Why.Length < 40).Select(guard => guard.Id));

    /// <summary>
    /// <b>The control.</b> The one failure path that <i>is</i> asserted, named, so that "make the rule pass"
    /// cannot be achieved by breaking the scan — if this goes red the reader above stopped finding
    /// assertions and the rule above became vacuous.
    /// </summary>
    [Fact]
    public void The_scan_finds_the_one_failure_path_that_is_already_asserted()
    {
        Assert.Contains(1006, AssertedIds());
        Assert.Contains(FailurePaths(), p => p.Id == 1006);
    }
}
