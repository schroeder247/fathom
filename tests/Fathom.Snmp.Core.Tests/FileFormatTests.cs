// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Text.RegularExpressions;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>Every file the formats reference shows is one Fathom reads, as the page says it reads it.</b>
/// <c>reference/file-formats.md</c> heads each example file with <c>&lt;!-- format: name --&gt;</c>: a saved variable set, a
/// recording, an engine state file, a credential. Each is read here by the product's own reader, and a recording is written
/// back and must come out as shown, so the page's tables (the tags, the types, the keys) cannot drift from the code.
/// </summary>
public sealed partial class FileFormatTests
{
    private static string Page => Path.Combine(Repository.Root, "docfx", "articles", "reference", "file-formats.md");

    [Fact]
    public void The_saved_variable_set_shown_is_read_as_the_page_says()
    {
        SnmpVariableSet set = SnmpVariableSet.FromJson(Shown("variable-set"));

        Assert.Equal(7, set.Count);
        Assert.Equal("core-1", set[Oid.Parse("1.3.6.1.2.1.1.5.0")].ToString(null));
        Assert.Equal(123456u, set[Oid.Parse("1.3.6.1.2.1.1.3.0")].ToUInt32());                            // TimeTicks, in hundredths
        Assert.Equal(Convert.FromHexString("001B21FF0007"), set[Oid.Parse("1.3.6.1.2.1.2.2.1.6.1")].ToByteArray());
        Assert.Equal(18446744073709551000UL, set[Oid.Parse("1.3.6.1.2.1.31.1.1.1.6.1")].ToUInt64());     // a Counter64 keeps every digit
        Assert.Equal(SmiType.IpAddress, set[Oid.Parse("1.3.6.1.2.1.4.20.1.1.10.0.0.1")].Type);
        Assert.Equal(set.Count, SnmpVariableSet.FromJson(set.ToJson()).Count);                             // and what it writes reads back
    }

    [Fact]
    public void The_recording_shown_is_read_and_written_as_the_page_says()
    {
        string shown = Shown("snmprec");
        SnmpVariableSet set = SnmpRecording.ReadSnmprec(new StringReader(shown));

        Assert.Equal("Acme switch | rev B", set[Oid.Parse("1.3.6.1.2.1.1.1.0")].ToString(null));         // a value may hold '|'
        Assert.Equal(SmiType.Gauge32, set[Oid.Parse("1.3.6.1.2.1.25.2.3.1.5.1")].Type);

        // Written back: OID order, lower-case hex, the tag the page's table gives each type -- the shown lines exactly, less the comment.
        using var written = new StringWriter();
        set.WriteSnmprec(written);
        string[] expected = [.. shown.Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(line => !line.StartsWith('#'))];
        Assert.Equal(expected, written.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public void The_engine_state_shown_is_read_and_counted_on_as_the_page_says()
    {
        string folder = Directory.CreateTempSubdirectory("fathom-engine-").FullName;
        try
        {
            string path = Path.Combine(folder, "agent.state");
            File.WriteAllText(path, Shown("engine-state"));

            SnmpEngineIdentity started = SnmpEngineIdentity.FromFile(path, 99999);

            Assert.Equal("80001F88054C3A2B1D9E0F11223344556677", Convert.ToHexString(started.EngineId.Span));
            Assert.Equal(13, started.Boots);                                                                  // one more start than the file said
            Assert.Contains("boots = 13", File.ReadAllText(path), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void The_credential_shown_is_read_as_the_page_says()
    {
        UsmUser user = UsmUserText.Parse("ops", Shown("credential"));

        Assert.Equal(AuthProtocol.HmacSha256, user.Auth);
        Assert.Equal(PrivProtocol.Aes128, user.Priv);
    }

    private static string Shown(string format)
    {
        Match fence = new Regex($"<!-- format: {format} -->\\n```(?:json|text)\\n(?<body>(?:(?!```).*\\n)*?)```")
            .Match(File.ReadAllText(Page).ReplaceLineEndings("\n"));
        Assert.True(fence.Success, $"file-formats.md shows no <!-- format: {format} --> example");
        return fence.Groups["body"].Value;
    }
}
