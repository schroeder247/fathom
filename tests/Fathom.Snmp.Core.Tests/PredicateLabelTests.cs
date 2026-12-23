// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A value is compared with the word the MIB gives it.</b> <c>Value == "down"</c> is what an operator writes, in a file,
/// on a command line and in the shell's <c>{ $_.Value -eq 'down' }</c>; only the shell understood it, and the other two
/// refused it as a comparison of an SnmpValue with a String.
/// </summary>
public sealed class PredicateLabelTests
{
    private static readonly MibNode Status = SnmpMib.Default.Find("ifOperStatus")!;

    private static SnmpVariableSample Sampled(long status)
        => new(new SnmpObjectReference("ifOperStatus.1", Status.Oid.Append(1)), SnmpValue.Integer(status), DateTimeOffset.UnixEpoch) { Definition = Status };

    [Theory]
    [InlineData("Value == \"down\"", true)]
    [InlineData("Value = \"Down\"", true)]                                      // as the shell's -eq: case is not the question
    [InlineData("Value==\"up\"", false)]
    [InlineData("Value != \"up\"", true)]
    [InlineData("Value <> \"down\"", false)]
    [InlineData("\"down\" == Value", true)]
    [InlineData("Object.Name == \"ifOperStatus.1\" && (Value == \"down\" || Value == \"dormant\")", true)]
    [InlineData("Object.Name == \"Value == \\\"down\\\"\"", false)]           // the words inside another text are that text
    [InlineData("Value == 2", true)]
    [InlineData("Text == \"down\"", true)]
    public void A_value_beside_a_word_is_compared_by_its_label(string predicate, bool matches)
        => Assert.Equal(matches, FathomPredicates.Compile(predicate)(Sampled(2)));

    /// <summary>A target that could not be read has no value, so it is neither down nor anything but down.</summary>
    [Theory]
    [InlineData("Value == \"down\"")]
    [InlineData("Value != \"down\"")]
    public void A_failure_matches_no_label(string predicate)
        => Assert.False(FathomPredicates.Compile(predicate)(SnmpVariableSample.FromFailure(new SnmpObjectReference("ifOperStatus.1", Status.Oid.Append(1)), new TimeoutException(), DateTimeOffset.UnixEpoch)));

    /// <summary>A quoted number is no label, and an enumeration's text never equals it: refused, not quietly never true.</summary>
    [Fact]
    public void A_quoted_number_is_refused()
        => Assert.Throws<ArgumentException>(() => FathomPredicates.Parse("Value == \"2\""));
}
