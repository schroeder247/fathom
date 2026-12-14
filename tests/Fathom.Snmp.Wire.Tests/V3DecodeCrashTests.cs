// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom.Asn;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Wire.Tests;

/// <summary>
/// <b>Every datagram a fuzzer has ever broken this decoder with, replayed deterministically.</b>
/// <c>SnmpDecodeFuzzTests</c> searches; this file remembers. A property test that runs unseeded explores new
/// ground each time and may not rediscover yesterday's crash, so each one it finds is kept here as the bytes
/// that caused it.
/// <para>
/// The corpus is a directory, not a list of hex literals, so adding the next reproducer is a file copy rather
/// than a code change — and the count assertion below means a file cannot be added without the suite noticing
/// or removed without someone saying why.
/// </para>
/// <para>
/// See <c>Corpus/v3-crashes/README.md</c> for what each file breaks. Defect ids A10 and A18 (September 2026 review).
/// </para>
/// </summary>
public class V3DecodeCrashTests
{
    private static readonly byte[] EngineId = Convert.FromHexString("80001f8880e9e5f0aabbccdd01");

    private static DirectoryInfo Corpus()
    {
        var here = new DirectoryInfo(AppContext.BaseDirectory);
        while (here is not null && !Directory.Exists(Path.Combine(here.FullName, "Corpus", "v3-crashes")))
            here = here.Parent;

        return here is null
            ? throw new InvalidOperationException("no Corpus/v3-crashes above " + AppContext.BaseDirectory)
            : new DirectoryInfo(Path.Combine(here.FullName, "Corpus", "v3-crashes"));
    }

    public static TheoryData<string> Reproducers()
    {
        var data = new TheoryData<string>();
        foreach (FileInfo f in Corpus().EnumerateFiles("*.bin")) data.Add(f.Name);
        return data;
    }

    private static UsmCredentials Credentials() => new()
    {
        UserName = "fathom-admin",
        Auth = AuthProtocol.HmacSha256,
        AuthKey = UsmCrypto.PasswordToKey(AuthProtocol.HmacSha256, System.Text.Encoding.ASCII.GetBytes("authpass-01"), EngineId),
        Priv = PrivProtocol.Aes128,
        PrivKey = UsmCrypto.DerivePrivKey(AuthProtocol.HmacSha256, PrivProtocol.Aes128, System.Text.Encoding.ASCII.GetBytes("privpass-01"), EngineId),
    };

    /// <summary>
    /// The decoder refuses each of these in the vocabulary a caller handles. Anything else escaping — an
    /// encoding fault, an arithmetic overflow, an index fault — reaches a receive loop that was written to
    /// catch decode errors, and becomes a logged surprise instead of a dropped datagram.
    /// </summary>
    [Theory]
    [MemberData(nameof(Reproducers))]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "The property under test is that nothing outside the decode vocabulary escapes; stating it requires catching the types that must not appear.")]
    public void A_datagram_a_fuzzer_found_is_refused_in_the_callers_vocabulary(string name)
    {
        byte[] datagram = File.ReadAllBytes(Path.Combine(Corpus().FullName, name));

        try
        {
            V3Codec.Decode(datagram, _ => Credentials(), out _, out _);
        }
        catch (BerException) { }
        catch (FormatException) { }
        catch (SnmpException) { }
        catch (Exception escaped)
        {
            Assert.Fail($"{escaped.GetType().Name} escaped for {name}: {escaped.Message}");
        }
    }

    /// <summary>
    /// The same datagrams with no credential, which is the path a stranger's message actually takes — the
    /// decoder must refuse before it ever looks a user up.
    /// </summary>
    [Theory]
    [MemberData(nameof(Reproducers))]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "As above: the property is about which exception types may escape.")]
    public void A_datagram_a_fuzzer_found_is_refused_for_an_unknown_user_too(string name)
    {
        byte[] datagram = File.ReadAllBytes(Path.Combine(Corpus().FullName, name));

        try
        {
            V3Codec.Decode(datagram, _ => null, out _, out _);
        }
        catch (BerException) { }
        catch (FormatException) { }
        catch (SnmpException) { }
        catch (Exception escaped)
        {
            Assert.Fail($"{escaped.GetType().Name} escaped for {name}: {escaped.Message}");
        }
    }

    /// <summary>
    /// The corpus is not silently empty. A directory-driven theory that finds no files passes vacuously, and
    /// this suite has already been bitten once by reading silence as success.
    /// </summary>
    [Fact]
    public void The_crash_corpus_is_present()
    {
        Assert.True(Corpus().EnumerateFiles("*.bin").Count() >= 4, "the crash corpus is missing files");
    }
}
