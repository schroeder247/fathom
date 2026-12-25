// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Runtime.InteropServices;
using Xunit;

[assembly: AssemblyFixture(typeof(Fathom.Secrets.Tests.SystemStore))]

namespace Fathom.Secrets.Tests;

/// <summary>
/// <b>This operating system's real store, with nothing of anybody's in it</b>: DPAPI over a file in a temporary folder, a
/// keychain made for the run, or a session bus with a GNOME keyring of its own.
/// </summary>
public sealed partial class SystemStore : IDisposable
{
    private readonly List<Process> _running = [];
    private readonly string? _absent;

    public SystemStore()
    {
        Folder = Directory.CreateTempSubdirectory("fathom-secrets-").FullName;
        if (OperatingSystem.IsMacOS())
        {
            string chain = Path.Combine(Folder, "test.keychain-db");
            Run("security", "create-keychain", "-p", "fathom", chain);
            Run("security", "unlock-keychain", "-p", "fathom", chain);
            Settings = new() { ["Keychain"] = chain };
        }
        else if (OperatingSystem.IsLinux())
        {
            Settings = [];
            // Neither is on every machine, and a build machine that lost them must not pass by testing nothing.
            if (new[] { "dbus-daemon", "gnome-keyring-daemon" }.Where(static tool => !OnPath(tool)).ToList() is { Count: > 0 } absent)
            {
                _absent = $"{string.Join(" and ", absent)} not installed (apt-get install dbus gnome-keyring libsecret-1-0)";
                if (Environment.GetEnvironmentVariable("CI") is { Length: > 0 }) throw new InvalidOperationException(_absent);
                return;
            }

            Process bus = Start("dbus-daemon", null, "--session", "--print-address", "--nofork");
            Session["DBUS_SESSION_BUS_ADDRESS"] = bus.StandardOutput.ReadLine()!;
            // The one word this process needs. The keyring's folders are the keyring's alone: .NET keeps files of its own in
            // XDG_RUNTIME_DIR, and this one is gone before the process is.
            foreach ((string name, string value) in Session) Assert.Equal(0, SetEnv(name, value, 1));
            Process keyring = Start("gnome-keyring-daemon", new(Session) { ["XDG_DATA_HOME"] = Folder, ["XDG_RUNTIME_DIR"] = Folder }, "--foreground", "--unlock", "--components=secrets");
            keyring.StandardInput.Write("fathom");
            keyring.StandardInput.Close();
            keyring.StandardOutput.ReadLine();                                            // it says where it is once it is there
        }
        else
        {
            Settings = new() { ["Path"] = Path.Combine(Folder, "secrets.json") };
        }
    }

    public string Folder { get; }

    /// <summary>What a store is opened with.</summary>
    public Dictionary<string, string> Settings { get; } = [];

    /// <summary>The Linux session's variables, for a program started in it.</summary>
    public Dictionary<string, string> Session { get; } = [];

    /// <summary>A store of its own, by a service or a file nothing else in the run uses.</summary>
    public Dictionary<string, string> Fresh()
    {
        if (_absent is not null) Assert.Skip(_absent);
        string own = Guid.NewGuid().ToString("N");
        return OperatingSystem.IsWindows()
            ? new() { ["Path"] = Path.Combine(Folder, own, "secrets.json") }
            : new(Settings) { ["Service"] = own };
    }

    public static string Run(string program, params string[] arguments)
    {
        using var ran = Process.Start(new ProcessStartInfo(program, arguments) { RedirectStandardOutput = true, RedirectStandardError = true })!;
        Task<string> error = ran.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        string output = ran.StandardOutput.ReadToEnd();
        ran.WaitForExit();
        return ran.ExitCode == 0 ? output : throw new InvalidOperationException($"{program} {string.Join(' ', arguments)}: {error.GetAwaiter().GetResult()}");
    }

    public void Dispose()
    {
        if (OperatingSystem.IsMacOS()) Run("security", "delete-keychain", Settings["Keychain"]);
        foreach (Process started in Enumerable.Reverse(_running))
        {
            started.Kill();
            started.WaitForExit();
            started.Dispose();
        }

        Directory.Delete(Folder, recursive: true);
    }

    private Process Start(string program, Dictionary<string, string>? environment, params string[] arguments)
    {
        var info = new ProcessStartInfo(program, arguments) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach ((string name, string value) in environment ?? []) info.Environment[name] = value;
        Process started = Process.Start(info)!;
        _running.Add(started);
        return started;
    }

    private static bool OnPath(string tool) => (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':').Any(folder => File.Exists(Path.Combine(folder, tool)));

    [LibraryImport("libc", EntryPoint = "setenv", StringMarshalling = StringMarshalling.Utf8)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int SetEnv(string name, string value, int overwrite);
}
