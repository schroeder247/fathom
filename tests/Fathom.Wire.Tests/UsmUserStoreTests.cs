// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Fathom.Wire.Tests;

/// <summary>The pluggable USM user stores: the caching decorator, the on-disk text form, and the native OS backends.</summary>
public sealed class UsmUserStoreTests
{
    private static UsmUser User(string name)
        => UsmUsers.Define(name, x => x.WithAuth(AuthProtocol.HmacSha256, "auth-pass-1234").WithPriv(PrivProtocol.Aes128, "priv-pass-1234"));

    [Fact]
    public void Cached_serves_a_stable_snapshot_within_the_ttl_then_refreshes()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UnixEpoch);
        var inner = new CountingStore();
        inner.Set(User("a"));
        IUsmUserStore cached = inner.WithCache(TimeSpan.FromSeconds(30), clock);

        IReadOnlyDictionary<string, UsmUser> first = cached.GetUsers();
        Assert.Same(first, cached.GetUsers());   // stable reference within the TTL
        Assert.Equal(1, inner.Reads);       // inner hit once

        inner.Set(User("a"), User("b"));    // a rotation happens behind the cache
        Assert.Same(first, cached.GetUsers());   // not yet visible — still cached
        Assert.Equal(1, inner.Reads);

        clock.Advance(TimeSpan.FromSeconds(31));
        IReadOnlyDictionary<string, UsmUser> refreshed = cached.GetUsers();
        Assert.NotSame(first, refreshed);   // TTL lapsed → new snapshot reference (UsmEngine's re-localize signal)
        Assert.Equal(2, inner.Reads);
        Assert.Equal(2, refreshed.Count);   // sees the rotation
    }

    [Fact]
    public void UsmUserText_round_trips()
    {
        UsmUser original = User("alice") with { ContextName = "ctx-A" };
        UsmUser parsed = UsmUserText.Parse("alice", UsmUserText.Format(original));

        Assert.Equal("alice", parsed.UserName);
        Assert.Equal(AuthProtocol.HmacSha256, parsed.Auth);
        Assert.Equal("auth-pass-1234", parsed.AuthPassword);
        Assert.Equal(PrivProtocol.Aes128, parsed.Priv);
        Assert.Equal("priv-pass-1234", parsed.PrivPassword);
        Assert.Equal("ctx-A", parsed.ContextName);
    }

    [Fact]
    public void Directory_store_reads_prefixed_credential_files()
    {
        string dir = Path.Combine(Path.GetTempPath(), "fathom-usm-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "usm.alice"), UsmUserText.Format(User("alice")));
            File.WriteAllText(Path.Combine(dir, "usm.bob"), UsmUserText.Format(User("bob")));
            File.WriteAllText(Path.Combine(dir, "ignore-me"), "not a usm credential");

            var store = new DirectoryUsmUserStore(dir, "usm.");
            List<string> names = store.GetUsers().Keys.OrderBy(n => n).ToList();

            Assert.Equal(new[] { "alice", "bob" }, names); // only the prefixed files, prefix stripped
        }
        finally { Directory.Delete(dir, recursive: true); }
    }


    [Fact]
    public void FromSystemdCredentials_reads_the_directory_systemd_hands_the_service()
    {
        // Under LoadCredential=, systemd sets CREDENTIALS_DIRECTORY and drops one file per credential;
        // FromSystemdCredentials is that convention, verbatim: {prefix}{user} files become USM users.
        // The test plays systemd: one credential file, usm.ops, in a directory it names.
        string dir = Directory.CreateTempSubdirectory("fathom-cred").FullName;
        string? saved = Environment.GetEnvironmentVariable("CREDENTIALS_DIRECTORY");
        try
        {
            File.WriteAllText(Path.Combine(dir, "usm.ops"),
                "auth=HmacSha256\nauthpass=auth-pass-1234\npriv=Aes128\nprivpass=priv-pass-1234\n");
            Environment.SetEnvironmentVariable("CREDENTIALS_DIRECTORY", dir);

            #region systemd-credentials
            // LoadCredential=usm.ops:/etc/fathom/usm.ops in the unit → $CREDENTIALS_DIRECTORY/usm.ops here.
            IUsmUserStore store = DirectoryUsmUserStore.FromSystemdCredentials();   // prefix "usm." by default
            IReadOnlyDictionary<string, UsmUser> users = store.GetUsers();

            UsmUser ops = users["ops"];                       // prefix stripped: the file names the user
            Console.WriteLine($"{ops.Auth} {ops.Priv}");      // prints: HmacSha256 Aes128
            #endregion

            Assert.Equal(AuthProtocol.HmacSha256, ops.Auth);
            Assert.Equal(PrivProtocol.Aes128, ops.Priv);
        }
        finally
        {
            Environment.SetEnvironmentVariable("CREDENTIALS_DIRECTORY", saved);
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void FromSystemdCredentials_outside_systemd_says_what_is_missing()
    {
        string? saved = Environment.GetEnvironmentVariable("CREDENTIALS_DIRECTORY");
        try
        {
            Environment.SetEnvironmentVariable("CREDENTIALS_DIRECTORY", null);
            var ex = Assert.Throws<InvalidOperationException>(() => DirectoryUsmUserStore.FromSystemdCredentials());
            Assert.Contains("CREDENTIALS_DIRECTORY", ex.Message, StringComparison.Ordinal);
            Assert.Contains("LoadCredential", ex.Message, StringComparison.Ordinal);
        }
        finally { Environment.SetEnvironmentVariable("CREDENTIALS_DIRECTORY", saved); }
    }

    private sealed class CountingStore : IUsmUserStore
    {
        private UsmUser[] _users = Array.Empty<UsmUser>();
        public int Reads { get; private set; }
        public void Set(params UsmUser[] users) => _users = users;
        public IReadOnlyDictionary<string, UsmUser> GetUsers() { Reads++; return _users.ToDictionary(u => u.UserName, StringComparer.Ordinal); }
    }

    /// <summary>
    /// <b>1109.</b> One credential file that will not parse must not take the others with it: the user is
    /// skipped and said by name, and every other user in the directory still exists.
    /// </summary>
    /// <remarks>
    /// It used to take them: the throw escaped <c>GetUsers</c>, which <c>UsmEngine</c> calls before its own
    /// decode guard, so a typo in one user's file dropped every v3 request from every user. A skipped user
    /// simply does not exist, so their requests draw <c>usmStatsUnknownUserNames</c> — diagnosable, and never
    /// a weaker credential.
    /// </remarks>
    [Fact]
    public void Directory_store_logs_a_credential_it_cannot_read_and_keeps_the_rest()
    {
        string dir = Directory.CreateTempSubdirectory("fathom-usm-unreadable").FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, "usm.alice"), UsmUserText.Format(User("alice")));
            File.WriteAllText(Path.Combine(dir, "usm.mangled"), "auth=NotAProtocol\n");

            var provider = new FakeLoggerProvider();
            var store = new DirectoryUsmUserStore(dir, "usm.", new LoggerFactory([provider]).CreateLogger("Fathom.Usm"));

            IReadOnlyDictionary<string, UsmUser> users = store.GetUsers();

            Assert.Equal(["alice"], users.Keys.Order(StringComparer.Ordinal));
            Assert.Contains(provider.Collector.GetSnapshot(), r => r.Id.Id == 1109);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
