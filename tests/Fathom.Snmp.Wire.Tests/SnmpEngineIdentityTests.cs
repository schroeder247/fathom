// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Fathom.Wire.Tests;

/// <summary>
/// <b>An engine's identity, across restarts and within a run.</b> RFC 3414 §2.2 keeps snmpEngineBoots in
/// non-volatile storage and counts snmpEngineTime from the start that moved it; replay protection (§3.2 step 7)
/// is the pair. A start is a call to <see cref="SnmpEngineIdentity.FromFile(string, uint, TimeProvider)"/>,
/// so a restart is the next call on the same file.
/// </summary>
public sealed class SnmpEngineIdentityTests
{
    private static readonly byte[] EngineId = Convert.FromHexString("80001F88046F7073");

    private static string StateFile() => Path.Combine(Directory.CreateTempSubdirectory("fathom-engine").FullName, "engine.state");

    /// <summary>The minting form: the ID is made once and kept, and every start after counts one more.</summary>
    [Fact]
    public void A_minted_identity_is_kept_and_its_boots_advance_with_every_start()
    {
        string path = StateFile();
        try
        {
            SnmpEngineIdentity first = SnmpEngineIdentity.FromFile(path, enterpriseNumber: 99999);
            SnmpEngineIdentity second = SnmpEngineIdentity.FromFile(path, enterpriseNumber: 99999);
            SnmpEngineIdentity third = SnmpEngineIdentity.FromFile(path, enterpriseNumber: 99999);

            Assert.Equal(1, first.Boots);
            Assert.Equal(first with { Boots = 2 }, second);
            Assert.Equal(first with { Boots = 3 }, third);
            Assert.Equal(third, SnmpEngineIdentity.FromText(File.ReadAllText(path)));
        }
        finally { Directory.Delete(Path.GetDirectoryName(path)!, recursive: true); }
    }

    /// <summary>
    /// <b>An engine ID that is given keeps its count the same way.</b> Being handed the ID excuses nothing:
    /// an engine that begins every run at one boots value takes yesterday's captured request again once its
    /// restarted clock is back within 150 seconds of the capture (RFC 3414 §3.2 7a).
    /// </summary>
    [Fact]
    public void A_given_engine_id_keeps_its_boots_across_starts()
    {
        string path = StateFile();
        try
        {
            SnmpEngineIdentity first = SnmpEngineIdentity.FromFile(path, EngineId);
            SnmpEngineIdentity second = SnmpEngineIdentity.FromFile(path, EngineId);

            Assert.Equal(new SnmpEngineIdentity(EngineId, 1), first);
            Assert.Equal(new SnmpEngineIdentity(EngineId, 2), second);
            Assert.Equal(second, SnmpEngineIdentity.FromText(File.ReadAllText(path)));
        }
        finally { Directory.Delete(Path.GetDirectoryName(path)!, recursive: true); }
    }

    /// <summary>
    /// <b>The count only ever advances.</b> A file that held another engine ID keeps counting under the one
    /// now given: a file cannot know an ID was never used before, and one set back to an ID it held earlier
    /// would otherwise meet that ID's old traffic at the old count.
    /// </summary>
    [Fact]
    public void A_state_file_that_held_another_engine_id_keeps_counting_under_the_one_given()
    {
        string path = StateFile();
        try
        {
            byte[] other = Convert.FromHexString("80001F8804616C74");
            SnmpEngineIdentity.FromFile(path, EngineId);
            SnmpEngineIdentity.FromFile(path, EngineId);

            SnmpEngineIdentity changed = SnmpEngineIdentity.FromFile(path, other);
            SnmpEngineIdentity back = SnmpEngineIdentity.FromFile(path, EngineId);

            Assert.Equal(new SnmpEngineIdentity(other, 3), changed);
            Assert.Equal(new SnmpEngineIdentity(EngineId, 4), back);
        }
        finally { Directory.Delete(Path.GetDirectoryName(path)!, recursive: true); }
    }

    /// <summary>RFC 3414 §2.2: the counter latches at 2³¹−1 and never wraps, and a latched engine does not start.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_counter_at_its_ceiling_refuses_to_start_rather_than_wrap(bool given)
    {
        string path = StateFile();
        try
        {
            File.WriteAllText(path, SnmpEngineIdentity.Format(new SnmpEngineIdentity(EngineId, SnmpEngineIdentity.MaxBoots)));

            InvalidOperationException refused = Assert.Throws<InvalidOperationException>(
                () => given ? SnmpEngineIdentity.FromFile(path, EngineId) : SnmpEngineIdentity.FromFile(path, enterpriseNumber: 99999));

            Assert.Contains("snmpEngineBoots", refused.Message, StringComparison.Ordinal);
            Assert.Equal(SnmpEngineIdentity.MaxBoots, SnmpEngineIdentity.FromText(File.ReadAllText(path))!.Boots);
        }
        finally { Directory.Delete(Path.GetDirectoryName(path)!, recursive: true); }
    }

    /// <summary>
    /// <b>Where the count is kept when nothing names a file</b>: one file per engine ID, under the directory a
    /// service manager gives the process for its state — systemd's <c>STATE_DIRECTORY</c>, the sibling of the
    /// <c>CREDENTIALS_DIRECTORY</c> the credential stores read — and under the account's local application
    /// data when there is none.
    /// </summary>
    [Fact]
    public void An_engines_default_state_file_is_its_own_under_the_state_directory()
    {
        string? saved = Environment.GetEnvironmentVariable("STATE_DIRECTORY");
        try
        {
            // As systemd writes it for a unit with two StateDirectory= entries: a search path, the unit's own first.
            Environment.SetEnvironmentVariable("STATE_DIRECTORY", string.Join(Path.PathSeparator, "/var/lib/collector", "/var/lib/other"));
            string served = SnmpEngineIdentity.StateFile(EngineId);

            Environment.SetEnvironmentVariable("STATE_DIRECTORY", null);
            string unserved = SnmpEngineIdentity.StateFile(EngineId);

            Assert.Equal(Path.Combine("/var/lib/collector", "fathom-snmp", "engines", "80001F88046F7073.state"), served);
            Assert.Equal(
                Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
                    "fathom-snmp", "engines", "80001F88046F7073.state"),
                unserved);
        }
        finally { Environment.SetEnvironmentVariable("STATE_DIRECTORY", saved); }
    }

    /// <summary>
    /// <b>The clock begins with the identity</b>, on the clock it was given: snmpEngineTime is whole seconds
    /// since this run began, and a copy of the identity tells the same time, because it is the same engine.
    /// </summary>
    [Fact]
    public void An_identitys_time_is_counted_from_its_start_on_its_clock()
    {
        var clock = new FakeTimeProvider();
        SnmpEngineIdentity identity = SnmpEngineIdentity.Create(99999, clock);

        Assert.Equal(0, identity.Time);
        clock.Advance(TimeSpan.FromSeconds(90.9));

        Assert.Equal(90, identity.Time);
        Assert.Equal(90, (identity with { Boots = identity.Boots }).Time);
    }

    [Fact]
    public void Time_rollover_advances_the_shared_engine_clock_and_persists_before_restarting()
    {
        string path = StateFile();
        try
        {
            var clock = new FakeTimeProvider();
            var engine = SnmpEngineIdentity.FromFile(path, 99999, clock);
            int hash = engine.GetHashCode();
            clock.Advance(TimeSpan.FromSeconds(int.MaxValue - 1));
            Assert.Equal((1, int.MaxValue - 1), engine.ReadClock());
            clock.Advance(TimeSpan.FromSeconds(1));
            Assert.Equal((2, 0), engine.ReadClock());
            Assert.Equal(hash, engine.GetHashCode());
            clock.Advance(TimeSpan.FromSeconds(31));
            Assert.Equal((2, 31), engine.ReadClock());
            Assert.Equal(3, SnmpEngineIdentity.FromFile(path, 99999, clock).Boots);
        }
        finally { Directory.Delete(Path.GetDirectoryName(path)!, recursive: true); }
    }
}
