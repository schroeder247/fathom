// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json.Nodes;
using Xunit;

namespace Fathom.Secrets.Tests;

/// <summary><b>What somebody else on a Windows machine could try with the file DPAPI's output is in.</b></summary>
[SupportedOSPlatform("windows")]
public sealed class DpapiTests(SystemStore system)
{
    public static bool Windows => OperatingSystem.IsWindows();

    public static bool Elevated => OperatingSystem.IsWindows() && Environment.IsPrivilegedProcess;

    private static SecurityIdentifier Everyone => new(WellKnownSidType.WorldSid, null);

    private static SecurityIdentifier Administrators => new(WellKnownSidType.BuiltinAdministratorsSid, null);

    private static SecurityIdentifier LocalSystem => new(WellKnownSidType.LocalSystemSid, null);

    private (FathomSecretVault Vault, string Path) Open(string scope)
    {
        Dictionary<string, string> settings = system.Fresh();
        settings["Scope"] = scope;
        return (FathomSecretVault.Open("dpapi", settings), settings["Path"]);
    }

    private static HashSet<IdentityReference> Readers(string path)
        => [.. new FileInfo(path).GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().Select(rule => rule.IdentityReference)];

    [Fact(Skip = "Windows", SkipUnless = nameof(Windows))]
    public void The_file_holds_no_secret_and_is_its_users_alone()
    {
        (FathomSecretVault vault, string path) = Open("CurrentUser");
        vault.Set("lab", "find-me-2026");

        Assert.DoesNotContain("find-me-2026", File.ReadAllText(path), StringComparison.Ordinal);
        using WindowsIdentity me = WindowsIdentity.GetCurrent();
        Assert.Equal([Administrators, LocalSystem, me.User!], Readers(path));
        Assert.Equal([path], Directory.GetFiles(Path.GetDirectoryName(path)!));              // nothing of the writing left beside it
    }

    [Fact(Skip = "Windows", SkipUnless = nameof(Windows))]
    public void A_secret_moved_under_another_name_is_not_read()
    {
        (FathomSecretVault vault, string path) = Open("CurrentUser");
        vault.Set("lab/community", "public-of-the-lab");
        vault.Set("core/auth", "auth-pass-2026");
        JsonNode held = JsonNode.Parse(File.ReadAllText(path))!;
        held["core/auth"] = held["lab/community"]!.GetValue<string>();
        File.WriteAllText(path, held.ToJsonString());

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => vault.Get("core/auth"));
        Assert.Contains("cannot decrypt", refused.Message, StringComparison.Ordinal);
        Assert.Equal("public-of-the-lab", vault.Get("lab/community"));
    }

    [Theory(Skip = "Windows", SkipUnless = nameof(Windows))]
    [InlineData("not json")]
    [InlineData("[1]")]
    [InlineData("""{"lab":7}""")]
    public void A_file_that_is_something_else_is_said_and_left(string text)
    {
        (FathomSecretVault vault, string path) = Open("CurrentUser");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);

        Assert.Contains("is not a file of secrets", Assert.Throws<InvalidOperationException>(() => vault.Get("lab")).Message, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => vault.Set("lab", "a-secret"));
        Assert.Equal(text, File.ReadAllText(path));
    }

    [Fact(Skip = "Windows", SkipUnless = nameof(Windows))]
    public void A_name_is_the_same_whatever_its_case()
    {
        (FathomSecretVault vault, _) = Open("CurrentUser");
        vault.Set("Lab/Auth", "first");
        Assert.Equal("first", vault.Get("lab/auth"));
        vault.Set("lab/auth", "second");
        Assert.Equal(["lab/auth"], vault.Names());
        Assert.Equal("second", vault.Get("LAB/AUTH"));
    }

    [Theory(Skip = "Windows", SkipUnless = nameof(Windows))]
    [InlineData("1")]
    [InlineData("Machine")]
    public void A_scope_is_one_of_the_two_by_name(string scope)
        => Assert.Contains($"Settings:Scope '{scope}'", Assert.Throws<InvalidOperationException>(() => Open(scope)).Message, StringComparison.Ordinal);

    [Fact(Skip = "Windows, elevated", SkipUnless = nameof(Elevated))]
    public void The_machines_file_is_the_administrators_and_keeps_who_they_let_read_it()
    {
        (FathomSecretVault vault, string path) = Open("LocalMachine");
        vault.Set("lab", "first");
        Assert.Equal([Administrators, LocalSystem], Readers(path));
        Assert.Equal(Administrators, new FileInfo(path).GetAccessControl().GetOwner(typeof(SecurityIdentifier)));

        var service = new SecurityIdentifier(WellKnownSidType.NetworkServiceSid, null);
        var file = new FileInfo(path);
        FileSecurity given = file.GetAccessControl(AccessControlSections.Access);
        given.AddAccessRule(new FileSystemAccessRule(service, FileSystemRights.Read, AccessControlType.Allow));
        file.SetAccessControl(given);
        vault.Set("lab", "second");

        Assert.Equal("second", vault.Get("lab"));
        Assert.Equal([Administrators, LocalSystem, service], Readers(path));
    }

    [Fact(Skip = "Windows, elevated", SkipUnless = nameof(Elevated))]
    public void The_machines_file_open_to_everyone_is_refused()
    {
        (FathomSecretVault vault, string path) = Open("LocalMachine");
        vault.Set("lab", "a-secret");
        var file = new FileInfo(path);
        FileSecurity given = file.GetAccessControl(AccessControlSections.Access);
        given.AddAccessRule(new FileSystemAccessRule(Everyone, FileSystemRights.Read, AccessControlType.Allow));
        file.SetAccessControl(given);

        Assert.Contains("is open to", Assert.Throws<InvalidOperationException>(() => vault.Get("lab")).Message, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => vault.Set("lab", "another"));
    }

    [Fact(Skip = "Windows, elevated", SkipUnless = nameof(Elevated))]
    public void A_file_or_a_folder_somebody_else_put_there_first_is_refused()
    {
        (FathomSecretVault vault, string path) = Open("LocalMachine");
        vault.Set("lab", "a-secret");
        var planter = new SecurityIdentifier(WellKnownSidType.NetworkServiceSid, null);
        var file = new FileInfo(path);
        var owned = new FileSecurity();
        owned.SetOwner(planter);
        file.SetAccessControl(owned);
        Assert.Contains("is owned by", Assert.Throws<InvalidOperationException>(() => vault.Get("lab")).Message, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => vault.Set("lab", "another"));

        file.Delete();
        var folder = new DirectorySecurity();
        folder.SetOwner(planter);
        file.Directory!.SetAccessControl(folder);
        Assert.Contains("the folder", Assert.Throws<InvalidOperationException>(() => vault.Set("lab", "another")).Message, StringComparison.Ordinal);
        Assert.False(File.Exists(path));
    }
}
