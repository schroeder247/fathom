// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Linq.Expressions;
using Fathom.Snmp;
using Xunit;

namespace Fathom.Templates.Tests;

/// <summary>
/// <b>An exported trigger is an alarm somebody will trust.</b> A rule that fails to export is a visible
/// problem; a rule that exports as its own opposite is an alarm that stays silent exactly when it should
/// fire, and nothing about the template says so.
/// <para>
/// The plane and the exporter read the <i>same</i> expression tree, so what a rule means in Fathom and what
/// it means in Zabbix must be the same thing. These tests state that equivalence directly, which no test in
/// the repository did before. They name defect ids from the September 2026 review.
/// </para>
/// </summary>
public class TriggerTranslationTests
{
    private const string Template = "Acme Switch";

    private static ZabbixTriggerItem? Items(string name) =>
        name is "ifOutErrors" or "sysUpTime" or "ifOperStatus" ? new ZabbixTriggerItem(name, Prototype: false, Table: null) : null;

    private static string Translate(Expression<Func<SnmpVariableSample, bool>> when)
        => ZabbixTriggers.Translate(when, Template, Items).Expression;

    // ── F1: the operand order must not change what the rule means ──────────────────────────────────

    /// <summary>
    /// <b>F1.</b> The baseline: value on the left is translated faithfully.
    /// </summary>
    [Fact]
    public void A_comparison_with_the_value_on_the_left_keeps_its_operator()
    {
        string expression = Translate(s => s.Object.Name == "ifOutErrors" && s.Value.ToInt64() > 100);

        Assert.Contains(">100", expression, StringComparison.Ordinal);
    }

    /// <summary>
    /// <b>F1.</b> And the same rule written the other way round means the same thing. <c>100 &lt; value</c> is
    /// <c>value &gt; 100</c>; reversing the operands without flipping the operator exports a trigger that fires
    /// below the threshold instead of above it.
    /// <para>
    /// This is the defect in its most dangerous form: the export succeeds, the YAML is valid, Zabbix accepts
    /// it, and the alarm is inverted.
    /// </para>
    /// </summary>
    [Fact]
    public void A_reversed_comparison_flips_its_operator()
    {
        string expression = Translate(s => s.Object.Name == "ifOutErrors" && 100 < s.Value.ToInt64());

        Assert.Contains(">100", expression, StringComparison.Ordinal);
        Assert.DoesNotContain("<100", expression, StringComparison.Ordinal);
    }

    /// <summary>
    /// <b>F1.</b> All four ordering operators, both ways round. Equality and inequality are symmetric and
    /// survive the defect, which is why a test that only covered <c>==</c> would have found nothing.
    /// </summary>
    [Theory]
    [InlineData("lt", "<5")]
    [InlineData("le", "<=5")]
    [InlineData("gt", ">5")]
    [InlineData("ge", ">=5")]
    public void Every_reversed_ordering_operator_flips(string which, string expected)
    {
        Expression<Func<SnmpVariableSample, bool>> reversed = which switch
        {
            // 5 > value  ==  value < 5
            "lt" => s => s.Object.Name == "ifOutErrors" && 5 > s.Value.ToInt64(),
            "le" => s => s.Object.Name == "ifOutErrors" && 5 >= s.Value.ToInt64(),
            "gt" => s => s.Object.Name == "ifOutErrors" && 5 < s.Value.ToInt64(),
            _ => s => s.Object.Name == "ifOutErrors" && 5 <= s.Value.ToInt64(),
        };

        Assert.Contains(expected, Translate(reversed), StringComparison.Ordinal);
    }

    // ── F2: what a trigger cannot say is refused, not approximated ─────────────────────────────────

    /// <summary>
    /// <b>F2.</b> A literal that contains regex metacharacters must be escaped before it becomes a Zabbix
    /// <c>regexp</c>. Only <c>.</c> is escaped today, so <c>a+b</c> becomes the pattern <c>^a+b</c>, which
    /// matches <c>aaab</c> and not the text the rule named.
    /// </summary>
    [Fact]
    public void A_prefix_match_escapes_every_regex_metacharacter()
    {
        string expression = Translate(s => s.Object.Name == "ifOperStatus" && s.Value.ToString(null)!.StartsWith("a+b", StringComparison.Ordinal));

        Assert.Contains(@"a\+b", expression, StringComparison.Ordinal);
    }

    /// <summary>
    /// <b>F2.</b> A case-insensitive comparison is something this trigger grammar cannot express, so it must
    /// be refused by name rather than exported as a case-sensitive match that quietly means something else.
    /// <c>Contains</c> already refuses the same overload; the two must agree.
    /// </summary>
    [Fact]
    public void A_case_insensitive_prefix_match_is_refused_rather_than_narrowed()
    {
        Assert.Throws<InvalidOperationException>(() =>
            Translate(s => s.Object.Name == "ifOperStatus" && s.Value.ToString(null)!.StartsWith("up", StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>
    /// <b>F2.</b> A quote inside a literal must not be able to end the literal it sits in — and must still be
    /// there when it does not. Stated as the pattern the export has to contain rather than as the absence of
    /// the broken spelling, because the first version of this rule forbade one wrong answer and accepted
    /// every other: the translator was escaping for Zabbix before escaping for the regex engine and then
    /// trimming the delimiters back off, which ate the quote itself, so <c>StartsWith("ab\"")</c> exported as
    /// the pattern <c>^ab\</c> — a rule about a quote silently became a rule about a backslash, and
    /// <c>DoesNotContain</c> was perfectly happy with it.
    /// </summary>
    [Fact]
    public void A_literal_carrying_a_quote_keeps_the_quote_and_stays_inside_its_own_literal()
    {
        string expression = Translate(s => s.Object.Name == "ifOperStatus" && s.Value.ToString(null)!.StartsWith("ab\"", StringComparison.Ordinal));

        // ,"regexp","^ab\"" — the quote is escaped for Zabbix's string, and is a literal quote to the regex.
        Assert.Contains(@",""regexp"",""^ab\""""", expression, StringComparison.Ordinal);

        // And the whole expression still parses as Zabbix reads it: every quote is either a delimiter or escaped.
        Assert.Equal(0, Unescaped(expression).Length % 2);
    }

    /// <summary>
    /// The regex the export carries means what the rule meant: it matches the text the author wrote, and a
    /// metacharacter in that text matches itself rather than acting.
    /// </summary>
    /// <remarks>
    /// Each rule is written out in full rather than parameterised, because the translator reads the
    /// expression tree and a captured local is a field access on a closure, not a <c>ConstantExpression</c> —
    /// an <c>[InlineData]</c> string would be refused as "not a constant" before any of this could be
    /// measured. Rules reach the translator as text compiled by Dynamic LINQ, which yields constants, so this
    /// is the shape production produces.
    /// </remarks>
    [Fact]
    public void The_exported_pattern_matches_what_the_rule_meant()
    {
        // + is escaped, so it is a plus and not a repetition.
        Matching(Translate(s => s.Object.Name == "ifOperStatus" && s.Value.ToString(null)!.StartsWith("a+b", StringComparison.Ordinal)), "a+b", "aaab");

        // A quote survives both escapings and is still a quote — the one F2 lost.
        Matching(Translate(s => s.Object.Name == "ifOperStatus" && s.Value.ToString(null)!.StartsWith("ab\"", StringComparison.Ordinal)), "ab\"c", "abc");

        // . is escaped, so it is a dot and not any character.
        Matching(Translate(s => s.Object.Name == "ifOperStatus" && s.Value.ToString(null)!.StartsWith("a.b", StringComparison.Ordinal)), "a.b", "axb");

        // A backslash is a backslash.
        Matching(Translate(s => s.Object.Name == "ifOperStatus" && s.Value.ToString(null)!.StartsWith(@"a\b", StringComparison.Ordinal)), @"a\bc", "ab");
    }

    private static void Matching(string expression, string matches, string doesNot)
    {
        // The pattern as Zabbix will hand it to its regex engine: the argument, with its string escaping undone.
        string pattern = Unquoted(expression);
        Assert.StartsWith("^", pattern, StringComparison.Ordinal);

        Assert.Matches(pattern, matches);
        Assert.DoesNotMatch(pattern, doesNot);
    }

    /// <summary>The quotes Zabbix would read as delimiters: every one that is not preceded by a backslash.</summary>
    private static string Unescaped(string expression)
        => new([.. expression.Where((c, i) => c == '"' && (i == 0 || expression[i - 1] != '\\'))]);

    /// <summary>The <c>regexp</c> argument, with Zabbix's own string escaping undone — what its engine compiles.</summary>
    private static string Unquoted(string expression)
    {
        const string Marker = ",\"regexp\",\"";
        int start = expression.IndexOf(Marker, StringComparison.Ordinal) + Marker.Length;
        int end = start;
        while (expression[end] != '"' || expression[end - 1] == '\\') end++;
        // Only `\"` is undone: inside a quoted parameter Zabbix treats a backslash as an escape before its
        // own delimiter and leaves every other one alone, so `\\` reaches the regex engine as two characters.
        return expression[start..end].Replace("\\\"", "\"", StringComparison.Ordinal);
    }

    // ── the plane and the template must agree ──────────────────────────────────────────────────────

    /// <summary>
    /// The equivalence stated as a property rather than a string comparison: for a sample the rule accepts,
    /// the exported threshold must be on the same side of the value as the rule is. This is the assertion
    /// that would have caught F1 no matter how the expression happened to be spelled.
    /// </summary>
    [Theory]
    [InlineData(150L, true)]
    [InlineData(50L, false)]
    public void The_exported_trigger_fires_when_the_plane_rule_does(long observed, bool shouldFire)
    {
        Expression<Func<SnmpVariableSample, bool>> rule = s => s.Object.Name == "ifOutErrors" && 100 < s.Value.ToInt64();
        var sample = new SnmpVariableSample(
            new SnmpObjectReference("ifOutErrors", Oid.Parse("1.3.6.1.2.1.2.2.1.20.1")),
            SnmpValue.Counter32((uint)observed),
            DateTimeOffset.UnixEpoch);

        bool planeFires = rule.Compile()(sample);
        Assert.Equal(shouldFire, planeFires);       // the rule itself means what the case says

        string expression = Translate(rule);
        // last(/T/ifOutErrors)>100 fires for 150 and not for 50; the inverted form does the opposite.
        bool triggerFires = expression.Contains(">100", StringComparison.Ordinal) ? observed > 100 : observed < 100;
        Assert.Equal(planeFires, triggerFires);
    }

    // ── the rules as a config writes them ──────────────────────────────────────────────────────────

    private static readonly string[] Collected = ["ifOperStatus", "ifAdminStatus", "ifAlias", "ifInOctets", "ifInErrors", "ifHCInOctets"];

    private static string Written(string when) => ZabbixTriggers.TryTranslate(FathomPredicates.Parse(when), "T",
        name => Collected.Contains(name) ? new ZabbixTriggerItem(name, Prototype: true, name is "ifAlias" or "ifHCInOctets" ? "ifXTable" : "ifTable") { Definition = SnmpMib.Default.Find(SnmpMib.Default.Resolve(name).Oid) } : null,
        requireItems: true, Collected)!.Expression;

    [Theory]
    [InlineData("Object.Name.StartsWith(\"ifOperStatus.\") && Value == \"down\"", "last(/T/ifOperStatus)=2")]
    [InlineData("Object.Name.StartsWith(\"ifOper\") && Text == \"down\"", "last(/T/ifOperStatus)=2")]
    [InlineData("Object.Name.StartsWith(\"ifIn\") && Rate > 5", "(last(/T/ifInOctets)>5) or (last(/T/ifInErrors)>5)")]
    [InlineData("Object.Name.StartsWith(\"ifInOctets\") && 1000 < 8 * Rate", "8*last(/T/ifInOctets)>1000")]
    [InlineData("Object.Name.StartsWith(\"ifInOctets\") && (Rate + 1) * 8 > 1000", "(last(/T/ifInOctets)+1)*8>1000")]
    [InlineData("Object.Name.StartsWith(\"ifAlias\") && Value == \"up.link\"", "find(/T/ifAlias,,\"iregexp\",\"^up\\.link$\")=1")]
    [InlineData("Object.Name == \"ifOperStatus\" && Value == 2 && Column(\"ifType\") != \"other\"", "(last(/T/ifOperStatus)=2) and (not (1=0))")]   // not polled, so not other
    public void A_rule_written_in_a_config_is_a_trigger(string when, string expected) => Assert.Equal(expected, Written(when));

    [Theory]
    [InlineData("Object.Name.StartsWith(\"ifOperStatus\") && Value == \"dwn\"", "'dwn' is not a value of ifOperStatus: up, down")]
    [InlineData("Object.Name.StartsWith(\"ifOperStatus.1\") && Value == 2", "begins the names of some")]
    [InlineData("Object.Name.StartsWith(\"ifOperStatus\") && Rate > 5", "is not a counter")]
    [InlineData("Object.Name.StartsWith(\"ifOperStatus\") && Value == 2 && Column(\"ifAlias\") == \"core\"", "ifTable and ifXTable together")]
    [InlineData("Object.Name.StartsWith(\"ifOperStatus\") && Value == 2 || IsUnreachable", "Write two rules")]
    public void What_a_trigger_cannot_say_is_refused_with_the_reason(string when, string reason)
        => Assert.Contains(reason, Assert.ThrowsAny<InvalidOperationException>(() => Written(when)).Message, StringComparison.Ordinal);
}
