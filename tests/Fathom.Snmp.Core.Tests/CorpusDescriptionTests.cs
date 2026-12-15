// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>The built-in corpus's descriptions: derived, and only from text whose licence allows it.</b> Columns 1–14 of
/// <c>mib-index.tsv</c> are the corpus as it has shipped; column 15, the DESCRIPTION, is generated here from the MIB
/// text in <c>tools/mib-descriptions</c>, and every file there must carry a licence that permits redistributing it
/// (that folder's README says which, and why). A node from any other module carries no description.
/// </summary>
public sealed partial class CorpusDescriptionTests
{
    private static string Corpus => Path.Combine(Repository.Root, "src", "Fathom.Snmp.Core", "Resources", "mib-index.tsv");

    private static string Vendored => Path.Combine(Repository.Root, "tools", "mib-descriptions");

    private const string Header =
        "# The built-in corpus. Columns 1-14 are the corpus as it ships (a group's and a compliance's objects filled from the module\n"
        + "# texts by MibConformanceTests, FATHOM_MIB_SOURCE=<dir>); column 15 (description) is derived from the MIB text\n"
        + "# in tools/mib-descriptions by CorpusDescriptionTests (FATHOM_WRITE_CORPUS=1) - do not edit; column 16 (a compliance's\n"
        + "# or a capabilities statement's refinements, as JSON) is filled from the module texts with the objects. Fields:\n"
        + "# name oid modules kind syntax tc enums access units displayhint index augments objects defval description refinements\n";

    /// <summary>
    /// Whether a module's text may be redistributed, text taken from it included: it carries the IETF Trust's BSD
    /// grant itself, or it is one of net-snmp's own modules, under net-snmp's BSD-style licence.
    /// </summary>
    internal static bool Permitted(string module, string text)
        => Whitespace().Replace(text, " ").Contains("Redistribution and use in source and binary forms", StringComparison.OrdinalIgnoreCase)
           || module.StartsWith("NET-SNMP-", StringComparison.Ordinal) || module.StartsWith("UCD-", StringComparison.Ordinal) || module == "LM-SENSORS-MIB";

    [Fact]
    public void Every_vendored_file_is_permitted_by_its_own_licence()
    {
        string[] files = Directory.GetFiles(Vendored, "*.txt");

        Assert.NotEmpty(files);
        Assert.All(files, file =>
        {
            string text = File.ReadAllText(file);
            foreach (SmiParsedModule module in SmiParser.ParseModules(text, Path.GetFileNameWithoutExtension(file)))
                Assert.True(Permitted(module.Name, text), $"{Path.GetFileName(file)} ({module.Name}) carries no licence that permits it here");
        });
    }

    [Fact]
    public void The_corpus_descriptions_are_generated_from_the_vendored_text()
    {
        string rendered = Render();
        if (Environment.GetEnvironmentVariable("FATHOM_WRITE_CORPUS") == "1") File.WriteAllText(Corpus, rendered);
        string actual = File.ReadAllText(Corpus).ReplaceLineEndings("\n");

        Assert.True(rendered == actual, "mib-index.tsv's descriptions do not match tools/mib-descriptions. Re-render with FATHOM_WRITE_CORPUS=1 and review the diff.");
    }

    [Fact]
    public void A_node_from_a_permitted_module_is_described_and_one_from_another_is_not()
    {
        SnmpMib mib = SnmpMib.Default;

        Assert.StartsWith("The total amount of real/physical memory", mib["memTotalReal"].Description, StringComparison.Ordinal);   // UCD-SNMP-MIB
        Assert.False(string.IsNullOrEmpty(mib["entPhysicalDescr"].Description));                                                // ENTITY-MIB (RFC 6933)
        Assert.Null(mib["ifDescr"].Description);                                                                                 // IF-MIB (RFC 2863): not permitted
    }

    // The frozen columns, and a description wherever a permitted module's text defines the same name at the same OID.
    private static string Render()
    {
        (string Name, string Text)[] sources = [.. Directory.GetFiles(Vendored, "*.txt").Order(StringComparer.Ordinal).Select(file => (Path.GetFileName(file), File.ReadAllText(file)))];
        var permitted = new HashSet<string>(StringComparer.Ordinal);
        foreach ((string name, string text) in sources)
            foreach (SmiParsedModule module in SmiParser.ParseModules(text, Path.GetFileNameWithoutExtension(name)))
                if (Permitted(module.Name, text)) permitted.Add(module.Name);

        var described = new Dictionary<(string Name, string Oid), string>();
        foreach (MibNode node in SmiImporter.Import(sources, SnmpMib.Default).Nodes)
            if (node.Description is { Length: > 0 } text && node.Module is { } module && permitted.Contains(module))
                described.TryAdd((node.Name, node.Oid.ToString()), Whitespace().Replace(text, " ").Trim());

        var output = new StringBuilder(Header);
        foreach (string line in File.ReadAllText(Corpus).ReplaceLineEndings("\n").Split('\n'))
        {
            if (line.Length == 0 || line[0] == '#') continue;
            string[] fields = line.Split('\t');
            string[] frozen = [.. fields.Take(14), .. Enumerable.Repeat(string.Empty, Math.Max(0, 14 - fields.Length))];
            output.Append(string.Join('\t', frozen));
            string? refinements = fields.Length > 15 && fields[15].Length > 0 ? fields[15] : null;
            if (described.TryGetValue((frozen[0], frozen[1]), out string? description)) output.Append('\t').Append(description);
            else if (refinements is not null) output.Append('\t');
            if (refinements is not null) output.Append('\t').Append(refinements);
            output.Append('\n');
        }

        return output.ToString();
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
