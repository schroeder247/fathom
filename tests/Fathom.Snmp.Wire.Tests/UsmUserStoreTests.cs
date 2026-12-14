// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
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
                "auth=HmacSha256\nauthPassword=auth-pass-1234\npriv=Aes128\nprivPassword=priv-pass-1234\n");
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

    /// <summary>
    /// <b>A credential that parses and is not a usable user is skipped the same way.</b> The store hands its
    /// users to an engine that derives a key from each one before any datagram is judged, so a user RFC 3414
    /// has no level for, or no key for, faults that derivation for everyone: authentication with nothing to
    /// derive from, privacy without authentication (§3.1 has no such level), a passphrase under the eight
    /// octets §11.2 requires. Each is the rule <see cref="UsmUser.Validate(string)"/> states, applied where the user
    /// is read, and said by name (event 1109).
    /// </summary>
    [Theory]
    [InlineData("auth=HmacSha256\n")]
    [InlineData("priv=Aes128\nprivPassword=priv-pass-1234\n")]
    [InlineData("auth=HmacSha256\nauthPassword=short\n")]
    [InlineData("auth=HmacSha256\nauthKey=00112233\n")]
    [InlineData("auth=HmacSha256\nauthPassword=auth-pass-1234\nengineId=8000\n")]
    public void Directory_store_skips_a_credential_that_is_not_a_usable_user_and_keeps_the_rest(string unusable)
    {
        string dir = Directory.CreateTempSubdirectory("fathom-usm-unusable").FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, "usm.alice"), UsmUserText.Format(User("alice")));
            File.WriteAllText(Path.Combine(dir, "usm.mallory"), unusable);

            var provider = new FakeLoggerProvider();
            var store = new DirectoryUsmUserStore(dir, "usm.", new LoggerFactory([provider]).CreateLogger("Fathom.Usm"));

            IReadOnlyDictionary<string, UsmUser> users = store.GetUsers();

            Assert.Equal(["alice"], users.Keys);
            Assert.Contains(provider.Collector.GetSnapshot(), r => r.Id.Id == 1109 && r.Message.Contains("'mallory'", StringComparison.Ordinal));
            Assert.Same(users, store.GetUsers());       // and a skipped file is not read again until it changes
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    /// <summary>
    /// <b>The text form carries everything a user is.</b> A key given instead of a passphrase (RFC 3414 §2.6's
    /// Ku, as hex) and the engine a user belongs to are a credential's words as much as its passphrase is; a
    /// file that said them once read back as a user with no key at all.
    /// </summary>
    [Fact]
    public void UsmUserText_round_trips_keys_and_the_engine_id()
    {
        string authKu = Convert.ToHexString(UsmCrypto.Ku(AuthProtocol.HmacSha256, "auth-pass-1234"));
        string privKu = Convert.ToHexString(UsmCrypto.Ku(AuthProtocol.HmacSha256, "priv-pass-1234"));
        UsmUser original = UsmUsers.Define("alice", x => x
            .WithAuthKey(AuthProtocol.HmacSha256, authKu)
            .WithPrivKey(PrivProtocol.Aes128, privKu)
            .WithEngineId("80001F8880AABBCCDD"));

        UsmUser parsed = UsmUserText.Parse("alice", UsmUserText.Format(original));

        Assert.Equal(original, parsed);
        Assert.Equal(authKu, parsed.AuthKey.Reveal());
        Assert.Equal(privKu, parsed.PrivKey.Reveal());
        Assert.Equal("80001F8880AABBCCDD", parsed.EngineId);
    }

    /// <summary>
    /// <b>A key the text form does not have is refused by name, never passed over.</b> A credential file is
    /// written by hand, and <c>authpass=</c> for <c>authPassword=</c> read as a user with a protocol and no
    /// passphrase — which said nothing until the first request failed to authenticate.
    /// </summary>
    [Fact]
    public void UsmUserText_refuses_a_key_it_does_not_know_and_names_it()
    {
        FormatException refused = Assert.Throws<FormatException>(
            () => UsmUserText.Parse("ops", "auth=HmacSha256\nauthpass=auth-pass-1234\n"));

        Assert.Contains("'authpass'", refused.Message, StringComparison.Ordinal);
        Assert.Contains("'ops'", refused.Message, StringComparison.Ordinal);
        Assert.Contains("authPassword", refused.Message, StringComparison.Ordinal);      // what it could have said
        Assert.DoesNotContain("auth-pass-1234", refused.Message, StringComparison.Ordinal);   // and never the value
    }
}
