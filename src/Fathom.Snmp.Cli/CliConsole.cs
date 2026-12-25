// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Diagnostics.CodeAnalysis;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Fathom.Cli;

/// <summary>
/// <b>The process's standard output and error, as fathom writes them</b>: UTF-8 without a byte-order mark on every
/// platform, whatever the locale or the console's code page says, and a standard output that says when its reader
/// has gone.
/// </summary>
/// <remarks>
/// <see cref="Console.Out"/> cannot say the second: .NET's console stream treats a closed pipe as success, so
/// <c>fathom walk … | head -1</c> would walk the whole target into a pipe nobody reads. A redirected standard output
/// is therefore written through a <see cref="FileStream"/> over the handle itself, whose write fails with the
/// system's own error, and <see cref="IsClosedPipe"/> names that error. A terminal stays the console's, which knows
/// terminals.
/// </remarks>
internal sealed class CliConsole : IDisposable
{
    // EPIPE: 32 on Linux, macOS and FreeBSD alike -- the errno a write to a pipe with no reader fails with once
    // SIGPIPE is ignored, as the runtime ignores it. An IOException made from an errno carries it as its HResult.
    private const int BrokenPipe = 32;

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);
    private readonly Encoding? _restore;

    private CliConsole(TextWriter output, TextWriter error, Encoding? restore)
    {
        Out = output;
        Error = error;
        _restore = restore;
    }

    /// <summary>Where results go.</summary>
    public TextWriter Out { get; }

    /// <summary>Where diagnostics, questions and the log go.</summary>
    public TextWriter Error { get; }

    /// <summary>
    /// Where a list or a secret is read from. A pipe is UTF-8, as what is written to one is: the console's own reader would
    /// read it in the console's code page, which on Windows is seldom that, and give another text without saying so.
    /// </summary>
    public TextReader In { get; } = Console.IsInputRedirected ? new StreamReader(Console.OpenStandardInput(), Utf8) : Console.In;

    /// <summary>Open the process's streams.</summary>
    public static CliConsole Open()
    {
        // The console's own writers -- a terminal's, and the log provider's -- follow this; on Windows it is also the
        // console's code page, which is put back as it was at the end. A process with no console has none to set.
        Encoding? restore = null;
        try
        {
            Encoding before = Console.OutputEncoding;
            Console.OutputEncoding = Utf8;
            if (OperatingSystem.IsWindows()) restore = before;
        }
        catch (IOException)
        {
            // no console attached: the redirected streams below are UTF-8 regardless
        }

        return new CliConsole(
            Console.IsOutputRedirected ? new StreamWriter(StandardOutput(), Utf8) { AutoFlush = true } : Console.Out,
            Console.IsErrorRedirected ? new StreamWriter(Console.OpenStandardError(), Utf8) { AutoFlush = true } : Console.Error,
            restore);
    }

    /// <summary>Whether a write failed because the reader of standard output closed it: <c>| head</c> has what it wanted.</summary>
    /// <param name="failure">The write's failure.</param>
    public static bool IsClosedPipe(IOException failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        return !OperatingSystem.IsWindows() && failure.HResult == BrokenPipe;
    }

    // A pipe is written unbuffered through a stream of its own, so every line is a write the system answers and the next
    // one after the reader has gone fails: the console's stream takes that failure silently. A file is the console's
    // stream, which writes where the descriptor stands: a FileStream keeps an offset of its own and leaves the shared one
    // where it was, so the next command in `{ fathom get a x; fathom get b x; } > f` wrote over this one's lines. Windows
    // gives no handle to open this way without P/Invoke; its console stream is used as it is.
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "the handle is the process's standard output: borrowed, never this stream's to close")]
    private static Stream StandardOutput()
    {
        if (OperatingSystem.IsWindows()) return Console.OpenStandardOutput();
        var direct = new FileStream(new SafeFileHandle(1, ownsHandle: false), FileAccess.Write, bufferSize: 0);
        return direct.CanSeek ? Console.OpenStandardOutput() : direct;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (!ReferenceEquals(In, Console.In)) In.Dispose();
        if (!ReferenceEquals(Out, Console.Out)) Out.Dispose();
        if (!ReferenceEquals(Error, Console.Error)) Error.Dispose();
        if (_restore is not null) Console.OutputEncoding = _restore;
    }
}
