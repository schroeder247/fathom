// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>A write that not every device took.</b> Thrown by the typed write on a scope or an environment
/// (<see cref="FathomScopeTypedWrites"/>) after every device was tried, so it says both halves: who failed and why, and who
/// now holds the new value.
/// </summary>
/// <remarks>
/// A SET is atomic on one device and on no more than one, so the devices in <see cref="Written"/> stay written. A device
/// that did not answer may have applied the write and lost the reply: read it back before trying again.
/// </remarks>
public sealed class FathomSetException : SnmpException
{
    private const int Listed = 5;

    /// <summary>Create the exception.</summary>
    /// <param name="object">What was written.</param>
    /// <param name="failures">Each device that did not take it, by name, and why.</param>
    /// <param name="written">Each device that did, by name.</param>
    public FathomSetException(string @object, IReadOnlyDictionary<string, Exception> failures, IReadOnlyCollection<string> written)
        : base(Say(@object, failures, written), failures?.Values.FirstOrDefault())
    {
        Failures = failures!;
        Written = written;
    }

    /// <summary>Create the exception.</summary>
    public FathomSetException() : this("a write failed") { }

    /// <summary>Create the exception.</summary>
    /// <param name="message">What failed.</param>
    public FathomSetException(string message) : base(message) { }

    /// <summary>Create the exception.</summary>
    /// <param name="message">What failed.</param>
    /// <param name="innerException">The cause.</param>
    public FathomSetException(string message, Exception innerException) : base(message, innerException) { }

    /// <summary>Each device that did not take the write, by name, and what it failed with.</summary>
    public IReadOnlyDictionary<string, Exception> Failures { get; } = new Dictionary<string, Exception>();

    /// <summary>Each device that took the write, by name.</summary>
    public IReadOnlyCollection<string> Written { get; } = [];

    private static string Say(string @object, IReadOnlyDictionary<string, Exception> failures, IReadOnlyCollection<string> written)
    {
        ArgumentNullException.ThrowIfNull(failures);
        ArgumentNullException.ThrowIfNull(written);
        string failed = Few(failures.Select(failure => $"{failure.Key} ({failure.Value.Message})"), failures.Count, "; ");
        string took = written.Count == 0 ? "None took it." : $"Written: {Few(written, written.Count, ", ")}.";
        return $"{@object}: {failures.Count} of {failures.Count + written.Count} devices did not take the write: {failed}. {took}";
    }

    private static string Few(IEnumerable<string> names, int count, string separator)
        => string.Join(separator, names.Take(Listed)) + (count > Listed ? $"{separator}and {count - Listed} more" : "");
}
