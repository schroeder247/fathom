// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Fathom.Snmp;

namespace Fathom.Cli;

/// <summary>
/// <b>The exit codes: the shell's contract.</b> A script tells "the switch is down" from "the passphrase is wrong"
/// from "I typed it wrong" by the code alone, so each is its own, small, and stays what it is: <c>fathom --help</c>
/// prints this table and the reference page repeats it. <c>2</c> is usage, as every shell tool has it; the codes a
/// shell itself gives (126 and up) are left to it, except the two it gives a process a signal ended, which a
/// command that was interrupted exits with.
/// </summary>
internal static class CliExit
{
    /// <summary>Done.</summary>
    public const int Done = 0;

    /// <summary>It could not be done on this machine: a file, a port or a permission; a MIB that does not compile or no longer holds.</summary>
    public const int Failed = 1;

    /// <summary>The command was wrong: an unknown word, a missing argument, a name no MIB defines, a value the object cannot hold.</summary>
    public const int Usage = 2;

    /// <summary>No answer: the target did not answer in time, or could not be reached.</summary>
    public const int NoAnswer = 3;

    /// <summary>Refused: the agent rejected the SNMPv3 user or its passphrases, or the principal may not do this.</summary>
    public const int Refused = 4;

    /// <summary>The agent answered, and its answer is an error: an error-status, or a message that breaks the protocol.</summary>
    public const int AgentError = 5;

    /// <summary>Some targets answered and some did not; each that did not is named on stderr.</summary>
    public const int Partial = 6;

    /// <summary>An error inside fathom: a bug, reported with its stack.</summary>
    public const int Internal = 7;

    /// <summary>Interrupted by Ctrl-C: the shell's 128 + SIGINT.</summary>
    public const int Interrupted = 130;

    /// <summary>Ended by SIGTERM: the shell's 128 + SIGTERM.</summary>
    public const int Terminated = 143;

    /// <summary>The table <c>fathom --help</c> prints, one line a code.</summary>
    public static IReadOnlyList<string> Help { get; } =
    [
        "0    done",
        "1    it could not be done on this machine: a file, a port or a permission; a MIB that does not compile or no longer holds",
        "2    the command was wrong: an unknown word, a missing argument, a name no MIB defines, a value the object cannot hold",
        "3    no answer: the target did not answer in time, or could not be reached",
        "4    refused: the agent rejected the SNMPv3 user or its passphrases, or the principal may not do this",
        "5    the agent answered with an error-status (noSuchName, notWritable, wrongType, ...)",
        "6    some targets answered and some did not: each that did not is named on stderr",
        "7    an error inside fathom: a bug, reported with its stack",
        "130  interrupted (Ctrl-C); 143 for SIGTERM. watch and serve run until then, and exit 0",
    ];

    /// <summary>The code a signal that ended the command means; an interruption nobody named is Ctrl-C's.</summary>
    /// <param name="signal">The signal that was raised, when one was.</param>
    public static int Of(PosixSignal? signal) => signal is PosixSignal.SIGTERM ? Terminated : Interrupted;

    /// <summary>
    /// The code a failure means. Whose fault it is decides: the target's silence, the agent's refusal and the
    /// agent's error are each their own; what the command named wrongly is usage; what this machine would not
    /// allow is <see cref="Failed"/>; and anything nobody designed for is <see cref="Internal"/>, never passed
    /// off as one of the others.
    /// </summary>
    /// <param name="failure">What ended the command.</param>
    public static int Of(Exception failure) => failure switch
    {
        // A name no loaded MIB defines is an SnmpException by type, but the caller's typo by meaning.
        SnmpUnknownObjectException => Usage,
        SnmpUnreachableException or SnmpOverloadedException => NoAnswer,
        SnmpAuthenticationException or SnmpRefusedException => Refused,
        SnmpErrorException { ErrorStatus: SnmpErrorStatus.AuthorizationError or SnmpErrorStatus.NoAccess } => Refused,
        SnmpException => AgentError,
        // A path that is not there is a word of the command; one that is there and may not be touched is the machine's.
        FileNotFoundException or DirectoryNotFoundException => Usage,
        UnauthorizedAccessException or SocketException or IOException => Failed,
        // A host name that resolves to nothing arrives as the FormatException SnmpAddress.Resolve throws: the
        // address as written names no target, which is the command's fault -- as a value the MIB cannot hold is.
        FormatException or ArgumentException or InvalidOperationException or InvalidDataException or NotSupportedException or KeyNotFoundException => Usage,
        _ => Internal,
    };

    /// <summary>
    /// The code for a read of several targets: done when all answered, the failure's own code when none did, and
    /// <see cref="Partial"/> when some did -- so a script can tell a dark scope from a scope with a dark corner.
    /// </summary>
    /// <param name="answered">How many targets answered.</param>
    /// <param name="failures">Why each of the others did not.</param>
    public static int Of(int answered, IReadOnlyCollection<Exception> failures)
        => failures.Count == 0 ? Done
            : answered > 0 ? Partial
            : failures.Select(Of).Distinct().Take(2).ToArray() is [int only] ? only : Partial;

    /// <summary>What a failure of this machine's is told to try, after its own message.</summary>
    /// <param name="failure">What ended the command.</param>
    public static string Describe(Exception failure) => failure switch
    {
        UnauthorizedAccessException => $"{failure.Message} This account may not: run elevated (sudo, or an elevated prompt), or choose a path it may write.",
        SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse } => $"{failure.Message}: another program holds that address and port; choose another port.",
        SocketException { SocketErrorCode: SocketError.AccessDenied } => $"{failure.Message}: ports below 1024 need elevation; choose a higher port, or run elevated.",
        // Which parameter it was is for whoever called the library; here it was a word of the command, or what was typed.
        ArgumentException { ParamName: { } parameter } => failure.Message.Replace($" (Parameter '{parameter}')", string.Empty, StringComparison.Ordinal),
        _ => failure.Message,
    };
}
