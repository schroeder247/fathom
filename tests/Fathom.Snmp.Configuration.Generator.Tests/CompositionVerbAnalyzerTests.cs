// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Microsoft.CodeAnalysis.CSharp.Testing;
using Microsoft.CodeAnalysis.Testing;
using Xunit;

namespace Fathom.Configuration.Generator.Tests;

/// <summary>
/// FA1001, clause by clause (CONVENTIONS §2a): a composition verb writes the one options graph, or takes only
/// code. The two types the rule keys on are stubbed — the rule is about shapes, not about the real packages.
/// </summary>
public sealed class CompositionVerbAnalyzerTests
{
    private const string Stubs = """
        namespace Microsoft.Extensions.DependencyInjection
        {
            public interface IServiceCollection { }
            public static class OptionsServiceCollectionExtensions
            {
                public static IServiceCollection Configure<TOptions>(this IServiceCollection services, System.Action<TOptions> configure) where TOptions : class => services;
            }
        }
        namespace Fathom
        {
            public sealed class FathomConfiguration { }
            public sealed class ThingOptions { }
        }
        """;

    [Fact]
    public Task A_verb_with_a_nameable_argument_that_never_writes_the_graph_is_reported() => Verify("""
        namespace Fathom
        {
            using Microsoft.Extensions.DependencyInjection;
            public static class ThingExtensions
            {
                public static IServiceCollection {|FA1001:AddThing|}(this IServiceCollection services, string name, System.Action<ThingOptions> configure) => services;
            }
        }
        """);

    [Fact]
    public Task A_generic_verb_with_a_nameable_argument_is_not_exempt() => Verify("""
        namespace Fathom
        {
            using Microsoft.Extensions.DependencyInjection;
            public static class ThingExtensions
            {
                public static IServiceCollection {|FA1001:AddThing|}<T>(this IServiceCollection services, string name) => services;
            }
        }
        """);

    [Fact]
    public Task A_verb_that_writes_the_graph_is_not_reported() => Verify("""
        namespace Fathom
        {
            using Microsoft.Extensions.DependencyInjection;
            public static class ThingExtensions
            {
                public static IServiceCollection AddThing(this IServiceCollection services, string name, System.Action<ThingOptions> configure)
                    => services.Configure<FathomConfiguration>(options => { });
            }
        }
        """);

    [Fact]
    public Task A_verb_whose_every_argument_is_code_is_exempt() => Verify("""
        namespace Fathom
        {
            using Microsoft.Extensions.DependencyInjection;
            public static class ThingExtensions
            {
                public static IServiceCollection AddThing(this IServiceCollection services, System.Action<ThingOptions> configure) => services;
                public static IServiceCollection AddThing(this IServiceCollection services, System.Type implementation) => services;
                public static IServiceCollection AddThing<TThing>(this IServiceCollection services) => services;
                public static IServiceCollection AddThing(this IServiceCollection services) => services;
            }
        }
        """);

    [Fact]
    public Task A_forwarding_overload_inherits_its_target_s_write() => Verify("""
        namespace Fathom
        {
            using Microsoft.Extensions.DependencyInjection;
            public static class ThingExtensions
            {
                public static IServiceCollection AddThing(this IServiceCollection services, string name) => AddThing(services, name, _ => { });
                public static IServiceCollection AddThing(this IServiceCollection services, string name, System.Action<ThingOptions> configure)
                    => services.Configure<FathomConfiguration>(options => { });
            }
        }
        """);

    private static Task Verify(string source)
    {
        var test = new CSharpAnalyzerTest<CompositionVerbAnalyzer, DefaultVerifier>
        {
            TestCode = Stubs + source,
            ReferenceAssemblies = ReferenceAssemblies.Net.Net80,
        };
        return test.RunAsync(TestContext.Current.CancellationToken);
    }
}
