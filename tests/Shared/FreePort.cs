// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Net;
using System.Net.Sockets;

namespace Fathom;

/// <summary>
/// <b>A port a test names before anything listens on it</b>: a configuration file, a command line, an HTTP prefix.
/// Linked into every test project (tests/Directory.Build.props). A test that can bind port 0 and read the port back
/// does that instead.
/// </summary>
/// <remarks>
/// Binding port 0, reading the port and letting it go hands out a port the system may give to the next socket anybody
/// opens, and the test hosts run side by side opening thousands: "Address already in use" was then a matter of time.
/// These ports are below the range any system gives out by itself (from 32768 on Linux, 49152 on macOS and Windows),
/// each test host holds a block of them for its lifetime by a lock on a file, and a port is handed out once.
/// </remarks>
internal static class FreePort
{
    private const int First = 21000;
    private const int BlockSize = 100;
    private const int Blocks = 100;

    private static readonly Lock s_gate = new();
    private static readonly List<FileStream> s_held = [];
    private static int s_block = -1;
    private static int s_next;
    private static int s_end;

    /// <summary>A loopback port nothing listens on, over UDP or TCP, and that no other test is given.</summary>
    public static int Next()
    {
        lock (s_gate)
        {
            while (true)
            {
                if (s_next == s_end) HoldABlock();
                int port = s_next++;
                if (IsFree(port)) return port;
            }
        }
    }

    private static void HoldABlock()
    {
        string folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "fathom-test-ports")).FullName;
        while (++s_block < Blocks)
        {
            int first = First + (s_block * BlockSize);
            try
            {
                s_held.Add(new FileStream(Path.Combine(folder, $"{first}.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
            }
            catch (IOException)
            {
                continue;   // another test host's
            }

            (s_next, s_end) = (first, first + BlockSize);
            return;
        }

        throw new InvalidOperationException($"every block of test ports is held; see {folder}");
    }

    private static bool IsFree(int port)
    {
        try
        {
            using var udp = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            using var tcp = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            udp.Bind(new IPEndPoint(IPAddress.Loopback, port));
            tcp.Bind(new IPEndPoint(IPAddress.Loopback, port));
            return true;
        }
        catch (SocketException)
        {
            return false;   // some other program's, or a range Windows keeps for itself
        }
    }
}
