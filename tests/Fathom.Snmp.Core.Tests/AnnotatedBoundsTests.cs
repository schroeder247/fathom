// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;
using Fathom.Tests;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A bound written as an annotation is a rule that something enforces.</b> The graph's validator walks the
/// graph and hands each section to the validator the framework generates from that section's own annotations, so
/// <c>[Range]</c> and <c>[Required]</c> are the one place a bound is stated and it holds at start. An agent's
/// <c>Concurrency</c> and <c>Bind</c>, a receiver's <c>Bind</c>, a user's <c>Name</c>, a policy's wire words and a
/// level's <c>Retries</c> used to be annotated and checked by nothing: the reflective validator on the root saw
/// only the root's own members, which carry none.
/// </summary>
public sealed class AnnotatedBoundsTests
{
    private static ValidateOptionsResult Validate(FathomConfiguration options)
        => new ServiceCollection()
            .AddFathom()
            .BuildValidated()
            .GetServices<IValidateOptions<FathomConfiguration>>()
            .Select(validator => validator.Validate(null, options))
            .FirstOrDefault(result => result.Failed) ?? ValidateOptionsResult.Success;

    private static void Refused(FathomConfiguration options, string key, string? says = null)
    {
        ValidateOptionsResult result = Validate(options);

        Assert.True(result.Failed, $"{key} was taken");
        Assert.Contains(key, result.FailureMessage, StringComparison.Ordinal);
        if (says is not null) Assert.Contains(says, result.FailureMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4097)]
    [InlineData(5_000_000)]
    public void An_agents_Concurrency_outside_1_to_4096_is_refused_naming_the_agent(int concurrency)
        => Refused(new FathomConfiguration().Agent("edge", agent => { agent.Bind = "127.0.0.1:0"; agent.Concurrency = concurrency; }), "Fathom:Agents:edge");

    [Fact]
    public void An_agents_Concurrency_inside_the_range_is_taken()
        => Assert.False(Validate(new FathomConfiguration().Agent("edge", agent => { agent.Bind = "127.0.0.1:0"; agent.Concurrency = 64; })).Failed);

    [Fact]
    public void An_agent_with_no_Bind_is_refused_naming_the_agent()
        => Refused(new FathomConfiguration().Agent("edge", agent => agent.Bind = " "), "Fathom:Agents:edge: ", "an agent needs a Bind");

    [Fact]
    public void A_receiver_with_no_Bind_is_refused_naming_the_receiver()
        => Refused(new FathomConfiguration().Receiver("traps", receiver => receiver.Bind = string.Empty), "Fathom:Receivers:traps: ", "a receiver needs a Bind");

    [Fact]
    public void A_user_with_no_Name_is_refused_naming_where_it_is()
    {
        var options = new FathomConfiguration { Security = new SnmpSecurityOptions() };
        options.Security.Users.Add(new SnmpUserOptions { Name = string.Empty });

        Refused(options, "Fathom:Security:Users:0: ", "a USM user needs a Name");
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(17)]
    public void A_policys_Retries_outside_0_to_16_is_refused_naming_the_policy(int retries)
    {
        var options = new FathomConfiguration();
        options.Policies["strict"] = new FathomPolicyOptions { Set = new FathomPolicySetOptions { Retries = retries } };

        Refused(options, "Fathom:Policies:strict:Set");
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(17)]
    public void A_levels_Retries_outside_0_to_16_is_refused_naming_the_level(int retries)
        => Refused(new FathomConfiguration().Environment("lab", lab => lab.Retries = retries), "Fathom:Environments:lab:Retries");

    /// <summary>
    /// The reflective validator (<c>ValidateDataAnnotations</c>) is gone: it needs unreferenced code, and it saw
    /// nothing. The generated validators are what read the annotations, with no reflection, under trimming too.
    /// </summary>
    [Fact]
    public void Nothing_validates_the_graph_by_reflection()
        => Assert.DoesNotContain(
            new ServiceCollection().AddFathom().BuildValidated().GetServices<IValidateOptions<FathomConfiguration>>(),
            validator => validator.GetType().Name.StartsWith("DataAnnotationValidateOptions", StringComparison.Ordinal));
}
