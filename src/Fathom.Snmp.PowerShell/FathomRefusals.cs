// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Management.Automation;
using Microsoft.Extensions.Options;

namespace Fathom.PowerShell;

/// <summary>
/// <b>A refusal a script can test for.</b> An exception that leaves a cmdlet as it was thrown gets its .NET type's name for
/// an id (<c>System.IO.InvalidDataException</c>), which says how the cmdlet is written and not what is wrong (beta PSB-010).
/// These give it the id about_Fathom lists.
/// </summary>
internal static class FathomRefusals
{
    /// <summary>An argument refused where no cmdlet is at hand to write the record: thrown, it is the cmdlet's own terminating error.</summary>
    /// <param name="message">What is wrong.</param>
    /// <param name="id">The id a script matches.</param>
    /// <param name="category">The shell's category.</param>
    /// <param name="item">What was given.</param>
    /// <param name="inner">What refused it, when something else did.</param>
    public static RuntimeException Refused(string message, string id, ErrorCategory category, object? item, Exception? inner = null)
        => new(message, inner, new ErrorRecord(new PSArgumentException(message, inner), id, category, item));

    /// <summary>Read a configuration, its failures under the module's ids: the file is not there, it cannot be read, or what it says is refused.</summary>
    /// <param name="path">What is read; the empty configuration when <see langword="null"/>.</param>
    /// <param name="read">The read.</param>
    public static FathomContext Read(string? path, Func<FathomContext> read)
    {
        try
        {
            return read();
        }
        catch (Exception missing) when (missing is FileNotFoundException or DirectoryNotFoundException)
        {
            throw Carried(missing, "PathNotFound", ErrorCategory.ObjectNotFound, path);
        }
        catch (Exception unread) when (unread is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or FormatException)
        {
            throw Carried(unread, "ConfigurationNotReadable", ErrorCategory.InvalidData, path);
        }
        catch (Exception refused) when (refused is InvalidOperationException or OptionsValidationException)
        {
            throw Carried(refused, "ConfigurationRefused", ErrorCategory.InvalidData, path);
        }
    }

    // The failure itself, so $_.Exception is what it was.
    private static RuntimeException Carried(Exception failure, string id, ErrorCategory category, object? item)
        => new(failure.Message, failure, new ErrorRecord(failure, id, category, item));
}
