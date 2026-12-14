// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>What an engine is built on: its users, and its identity.</b> Both are handed to it, and an engine is
/// the authoritative side — what it accepts of either is what every manager and every notification receiver
/// then has to live with.
/// </summary>
public sealed class UsmEngineTests
{
    private static readonly byte[] EngineId = [0x80, 0x00, 0x1f, 0x88, 0x04, 0x65, 0x6e, 0x67, 0x31];

    private static UsmUser Known() => UsmUsers.Define("operator", u => u.WithAuth(AuthProtocol.HmacSha256, "auth-pass-1234"));

    /// <summary>
    /// <b>A user the engine cannot derive a key for is refused by name, where the engine is built.</b> A store
    /// is a deployment's own code, and nothing obliges it to have validated what it hands over; the engine
    /// derives a key from every user before it judges a datagram, so the fault surfaced from inside that
    /// derivation, as whatever the hash or the provider raised, naming no user. The rule is the user's own
    /// (<see cref="UsmUser.Validate(string)"/>): the name, and what is wrong with it.
    /// </summary>
    [Fact]
    public void A_user_no_key_can_be_derived_for_is_refused_by_name_where_the_engine_is_built()
    {
        var unusable = new UsmUser { UserName = "mallory", Auth = AuthProtocol.HmacSha256 };   // a protocol, and nothing to derive from

        ArgumentException refused = Assert.Throws<ArgumentException>(() => new UsmEngine(EngineId, [Known(), unusable]));

        Assert.Contains("'mallory'", refused.Message, StringComparison.Ordinal);
        Assert.Contains("HmacSha256", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// <b>An engine's time is its identity's</b> (RFC 3414 §2.2: one snmpEngineTime per engine, counted since
    /// its boots last moved). The engine is one of the things that speak under an identity, beside every
    /// sender of its traps; built a minute and a half into the run, it tells the run's time, not its own age,
    /// so a manager that learned the clock from a trap finds the engine's answers inside the same window.
    /// </summary>
    [Fact]
    public void An_engines_time_is_its_identitys()
    {
        var clock = new FakeTimeProvider();
        SnmpEngineIdentity identity = SnmpEngineIdentity.FromEngineId(EngineId, boots: 4, clock);
        clock.Advance(TimeSpan.FromSeconds(90));
        var engine = new UsmEngine(identity, new InMemoryUsmUserStore([Known()]));
        clock.Advance(TimeSpan.FromSeconds(30));

        Assert.Equal(120, identity.Time);
        Assert.Equal(120, engine.EngineTime);
        Assert.Equal(4, engine.EngineBoots);
    }
}
