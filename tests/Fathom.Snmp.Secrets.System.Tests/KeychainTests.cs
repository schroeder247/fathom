// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Xunit;

namespace Fathom.Secrets.Tests;

/// <summary><b>What another program on a Mac could try, and what a keychain that is not open says.</b></summary>
public sealed class KeychainTests(SystemStore system)
{
    public static bool MacOS => OperatingSystem.IsMacOS();

    // Who may read each item, in security's words; asking for that shows no secret and asks nobody.
    private static string AccessTo(string chain, string service)
        => SystemStore.Run("security", "dump-keychain", "-a", chain).Split("keychain: ").Single(item => item.Contains(service, StringComparison.Ordinal));

    [Fact(Skip = "macOS", SkipUnless = nameof(MacOS))]
    public void An_item_another_program_left_open_is_replaced_and_not_filled()
    {
        // A keychain of its own: dump-keychain walks every item, and fails on one that another test removes under it.
        const string service = "fathom-open-item";
        string chain = Path.Combine(system.Folder, "planted.keychain-db");
        SystemStore.Run("security", "create-keychain", "-p", "fathom", chain);
        try
        {
            SystemStore.Run("security", "unlock-keychain", "-p", "fathom", chain);
            FathomSecretVault vault = FathomSecretVault.Open("keychain", new Dictionary<string, string> { ["Keychain"] = chain, ["Service"] = service });
            vault.Set("lab", "ours");
            string ours = AccessTo(chain, service);
            Assert.NotEmpty(Readers(ours));
            Assert.True(vault.Remove("lab"));

            SystemStore.Run("security", "add-generic-password", "-A", "-s", service, "-a", "lab", "-w", "planted", chain);
            Assert.NotEqual(Readers(ours), Readers(AccessTo(chain, service)));
            vault.Set("lab", "ours");

            Assert.Equal("ours", vault.Get("lab"));
            Assert.Equal(Readers(ours), Readers(AccessTo(chain, service)));
        }
        finally { SystemStore.Run("security", "delete-keychain", chain); }

        // Each access entry: what it lets a program do, and which programs. Sorted, because macOS lists the same entries in
        // one order or another from one save to the next.
        static string[] Readers(string item) => [.. item.Split("entry ").Skip(1).Select(entry => string.Join("; ", entry.Split('\n', StringSplitOptions.TrimEntries)
            .Where(line => line.StartsWith("authorizations", StringComparison.Ordinal) || line.StartsWith("applications", StringComparison.Ordinal)))).Order(StringComparer.Ordinal)];
    }

    [Fact(Skip = "macOS", SkipUnless = nameof(MacOS))]
    public void A_locked_keychain_is_said_to_be_and_not_to_be_empty()
    {
        string chain = Path.Combine(system.Folder, "locked.keychain-db");
        SystemStore.Run("security", "create-keychain", "-p", "fathom", chain);
        try
        {
            FathomSecretVault vault = FathomSecretVault.Open("keychain", new Dictionary<string, string> { ["Keychain"] = chain });
            SystemStore.Run("security", "lock-keychain", chain);
            Assert.Contains("is locked", Assert.Throws<InvalidOperationException>(() => vault.Get("lab")).Message, StringComparison.Ordinal);
        }
        finally { SystemStore.Run("security", "delete-keychain", chain); }
    }

    [Fact(Skip = "macOS", SkipUnless = nameof(MacOS))]
    public void A_keychain_that_is_not_there_is_named_and_not_made()
    {
        string chain = Path.Combine(system.Folder, "absent.keychain-db");
        FathomSecretVault vault = FathomSecretVault.Open("keychain", new Dictionary<string, string> { ["Keychain"] = chain });

        Assert.Contains("absent.keychain-db", Assert.Throws<InvalidOperationException>(() => vault.Get("lab")).Message, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => vault.Set("lab", "a-secret"));
        Assert.False(File.Exists(chain));
    }
}
