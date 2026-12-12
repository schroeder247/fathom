// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>One shape, so a reader can see what a word is pinned to.</b> The root is properties, one per concern —
/// the shape <c>HostApplicationBuilder</c> recommends — and beneath a property the chain descends the tree it
/// describes: a noun descends, a verb binds to the noun it follows, and a verb is its key prefixed <c>With</c>.
/// </summary>
/// <remarks>
/// Two facts keep it, and both are the compiler's rather than a convention. An environment <i>is</i> a scope,
/// so the words they share are declared once on <see cref="IFathomScopeWords"/> and the verbs are generic over
/// it; and the root implements none of those words, so a scope's cadence cannot be written where it would read
/// as the context's.
/// </remarks>
public sealed class OneShapeTests
{
    // ── the environment is a scope, and the root is not ────────────────────────────────────────────

    /// <summary>The runtime says it — <c>FathomEnvironment : FathomScope</c> — and so does the options graph.</summary>
    [Fact]
    public void The_environment_and_a_scope_hold_the_same_words_and_the_root_holds_none_of_them()
    {
        Assert.True(typeof(IFathomScopeWords).IsAssignableFrom(typeof(FathomEnvironmentOptions)));
        Assert.True(typeof(IFathomScopeWords).IsAssignableFrom(typeof(FathomScopeOptions)));
        Assert.False(typeof(IFathomScopeWords).IsAssignableFrom(typeof(FathomConfiguration)));
        Assert.False(typeof(ISnmpReachWords).IsAssignableFrom(typeof(FathomConfiguration)));
        Assert.True(typeof(FathomEnvironment).IsAssignableTo(typeof(FathomScope)));
    }

    /// <summary>
    /// <b>Declared once, not twice.</b> A word both levels have is a word the API should know about once
    /// (CONVENTIONS, the census audit): exactly one declaration takes a scope, and it is generic over the
    /// interface the word is declared on — the scope words, the reach words, or the wire words.
    /// </summary>
    [Theory]
    [InlineData("WithInterval", typeof(IFathomScopeWords))]
    [InlineData("WithStagger", typeof(IFathomScopeWords))]
    [InlineData("WithLogging", typeof(IFathomScopeWords))]
    [InlineData("Variable", typeof(IFathomScopeWords))]
    [InlineData("Scope", typeof(IFathomScopeWords))]
    [InlineData("Target", typeof(IFathomScopeWords))]
    [InlineData("Assign", typeof(IFathomScopeWords))]
    [InlineData("WithWatches", typeof(IFathomScopeWords))]
    [InlineData("WithCommunity", typeof(ISnmpReachWords))]
    [InlineData("WithUser", typeof(ISnmpReachWords))]
    [InlineData("WithTimeout", typeof(ISnmpWireWords))]
    [InlineData("WithRetries", typeof(ISnmpWireWords))]
    [InlineData("WithDeadline", typeof(ISnmpWireWords))]
    [InlineData("WithInFlight", typeof(ISnmpWireWords))]
    [InlineData("WithRate", typeof(ISnmpWireWords))]
    [InlineData("WithBreaker", typeof(ISnmpWireWords))]
    public void A_word_both_levels_have_is_declared_once(string verb, Type declaredOn)
    {
        MethodInfo[] named = [.. typeof(FathomConfigurationExtensions)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(method => method.Name == verb)];

        MethodInfo shared = Assert.Single(named, Accepts);
        Assert.True(shared.IsGenericMethodDefinition, $"{verb} takes a scope without being generic over one");
        Assert.Contains(declaredOn, shared.GetGenericArguments()[0].GetInterfaces());

        // Whether a method can be called with the environment or a scope as its receiver: the generic one
        // through its constraint, a concrete one through its declared parameter type.
        static bool Accepts(MethodInfo method)
        {
            Type receiver = method.GetParameters()[0].ParameterType;
            return receiver.IsGenericParameter
                ? receiver.GetInterfaces().Contains(typeof(ISnmpWireWords))
                : receiver == typeof(FathomEnvironmentOptions) || receiver == typeof(FathomScopeOptions);
        }
    }

    /// <summary>And it chains from either receiver, keeping the type it started with, descending as it goes.</summary>
    [Fact]
    public void A_shared_word_chains_from_either_receiver()
    {
        var configuration = new FathomConfiguration();
        configuration.Environments.Add("acme", acme => acme
            .WithInterval(TimeSpan.FromSeconds(30))
            .WithTimeout(TimeSpan.FromSeconds(2))
            .Scope("hq", hq => hq
                .WithInterval(TimeSpan.FromSeconds(10))
                .WithCommunity("hq-ro")
                .Variable("system")
                .Target("core-1", "10.0.0.1", t => t.WithTags("role=core"))));

        FathomEnvironmentOptions acme = configuration.Environments["acme"];
        Assert.Equal(TimeSpan.FromSeconds(30), acme.Interval);
        Assert.Equal(TimeSpan.FromSeconds(2), acme.Timeout);
        Assert.Equal(TimeSpan.FromSeconds(10), acme.Scopes["hq"].Interval);
        Assert.Equal("hq-ro", acme.Scopes["hq"].Community);
        Assert.Equal("system", Assert.Single(acme.Scopes["hq"].Variables).OidPrefix);
        Assert.Equal("core", Assert.Single(acme.Scopes["hq"].Targets).Tags["role"]);
    }

    /// <summary>A verb is its key, prefixed <c>With</c>: what the YAML calls <c>Interval</c> the chain calls <c>WithInterval</c>.</summary>
    [Theory]
    [InlineData(typeof(FathomEnvironmentOptions))]
    [InlineData(typeof(FathomScopeOptions))]
    [InlineData(typeof(SnmpTargetOptions))]
    [InlineData(typeof(FathomWatchOptions))]
    [InlineData(typeof(FathomPolicySetOptions))]
    [InlineData(typeof(SnmpChannelOptions))]
    [InlineData(typeof(SnmpReceiverOptions))]
    [InlineData(typeof(FathomLoggingOptions))]
    public void A_With_verb_names_the_key_it_writes(Type options)
    {
        HashSet<string> keys = [.. options.GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(p => p.Name)];
        IEnumerable<string> verbs = typeof(FathomConfigurationExtensions)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(method => method.Name.StartsWith("With", StringComparison.Ordinal))
            .Where(method => method.GetParameters()[0].ParameterType is { } receiver
                && (receiver == options || (receiver.IsGenericParameter && receiver.GetGenericParameterConstraints().All(c => c.IsAssignableFrom(options)))))
            .Select(method => method.Name["With".Length..])
            .Distinct();

        // The key itself, or one entry of a keyed collection: WithKind writes one of Kinds, as Variable writes one of Variables.
        Assert.All(verbs, verb => Assert.True(keys.Contains(verb) || keys.Contains(verb + "s"), $"With{verb} on {options.Name} names no key"));
    }

    // ── the root: properties, and a path beneath each ──────────────────────────────────────────────

    /// <summary>
    /// <b>A section is a property, a row is <c>Add</c>, and the row is the handle.</b> The same words the
    /// chain's nouns write — so holding a path and descending it later is the same configuration.
    /// </summary>
    [Fact]
    public void A_row_added_by_hand_and_by_the_chain_write_the_same_graph()
    {
        var byHand = new FathomConfiguration();
        FathomEnvironmentOptions acme = byHand.Environments.Add("acme");
        FathomScopeOptions hq = acme.Scopes.Add("hq").WithCommunity("hq-ro");
        hq.Targets.Add("core-1", "10.40.1.1").WithTags("role=core");
        byHand.Watches.Add("system").WithObjects("sysUpTime.0");

        FathomConfiguration chained = new FathomConfiguration()
            .Environment("acme", a => a.Scope("hq", h => h.WithCommunity("hq-ro").Target("core-1", "10.40.1.1", t => t.WithTags("role=core"))))
            .Watch("system", w => w.WithObjects("sysUpTime.0"));

        Assert.Equal(FathomConfiguration.ToJson(chained), FathomConfiguration.ToJson(byHand));
    }

    /// <summary>A second <c>Add</c> under one name continues that row — the <c>AddHttpClient</c> rule — in the chain as by hand.</summary>
    [Fact]
    public void A_row_named_twice_is_one_row()
    {
        FathomConfiguration configuration = new FathomConfiguration()
            .Environment("acme", a => a.WithInterval(TimeSpan.FromSeconds(30)))
            .Environment("acme", a => a.Scope("hq", h => h.Target("core-1", "10.40.1.1")));

        FathomEnvironmentOptions acme = Assert.Single(configuration.Environments).Value;
        Assert.Equal(TimeSpan.FromSeconds(30), acme.Interval);
        Assert.Single(acme.Scopes["hq"].Targets);
    }

    /// <summary>
    /// <c>AddFathom</c> takes the configuration as a chain, the same way it takes it as a file — one door, and the
    /// root inside it is properties per concern, not a chain of siblings.
    /// </summary>
    [Fact]
    public void The_chain_and_the_file_go_through_one_door()
    {
        ServiceCollection services = [];
        services.AddFathom(snmp =>
        {
            snmp.Environments.Add("production", env => env
                .WithInterval(TimeSpan.FromSeconds(30))
                .Scope("hq", hq => hq.Target("core-1", "10.0.0.1", t => t.WithTags("core"))));
            snmp.Watches.Add("up", w => w.WithInterval(TimeSpan.FromSeconds(5)).WithObjects("sysUpTime.0"));
        });

        FathomConfiguration bound = services.BuildServiceProvider()
            .GetRequiredService<IOptionsMonitor<FathomConfiguration>>().CurrentValue;

        FathomEnvironmentOptions production = bound.Environments["production"];
        Assert.Equal(TimeSpan.FromSeconds(30), production.Interval);
        Assert.Equal("core-1", Assert.Single(production.Scopes["hq"].Targets).Name);
        Assert.Equal(["core"], Assert.Single(production.Scopes["hq"].Targets).Tags.Keys);
        Assert.Equal("sysUpTime.0", Assert.Single(bound.Watches["up"].Objects));
    }

    /// <summary>
    /// A chain layers onto a configuration rather than replacing it, because both write the same graph — which is
    /// what lets a deployment add to an estate declared in a file without restating it.
    /// </summary>
    [Fact]
    public void A_chain_adds_to_what_a_file_already_said()
    {
        ServiceCollection services = [];
        services.AddFathom(snmp => snmp.Environment("lab", lab => lab.Scope("hq", hq => hq.Target("core-1", "10.0.0.1"))));
        services.AddFathom(snmp => snmp.Environment("lab", lab => lab.Scope("branch", branch => branch.Target("edge-1", "10.1.0.1"))));

        FathomConfiguration bound = services.BuildServiceProvider()
            .GetRequiredService<IOptionsMonitor<FathomConfiguration>>().CurrentValue;

        Assert.Equal(["branch", "hq"], bound.Environments["lab"].Scopes.Keys.Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// The verbs that write the root's sections are exactly the sections — the core's own, and a part's by its name
    /// (<c>GetSection</c>, <c>WithSection</c>) — so nothing at the root reads as a scope's word.
    /// </summary>
    [Fact]
    public void Only_the_roots_own_sections_are_reachable_at_the_root()
    {
        HashSet<string> reachable = [.. typeof(FathomConfigurationExtensions)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(method => method.GetParameters()[0].ParameterType == typeof(FathomConfiguration))
            .Select(method => method.Name)];

        Assert.Equal(
            ["AddUser", "Agent", "Channel", "Environment", "GetSection", "Policy", "Receiver", "Sink", "Watch", "WithApi", "WithExchange", "WithIdentify", "WithLogging", "WithMibs", "WithSection", "WithSecurity"],
            reachable.Order(StringComparer.Ordinal));
    }
}
