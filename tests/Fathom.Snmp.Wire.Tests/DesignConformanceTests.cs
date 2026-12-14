// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Reflection;
using System.Runtime.CompilerServices;
using Fathom.Snmp;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Fathom.Wire.Tests;

/// <summary>
/// The wire tier against the general C# design philosophy (Part IX.7; applied in <c>docs/PHILOSOPHY-APPLIED.md</c>) — the rows that are not already
/// build errors. Same shape as the core's <c>DesignConformanceTests</c>; this assembly has no DI surface.
/// </summary>
public sealed class DesignConformanceTests
{
    private static readonly Assembly Library = typeof(Oid).Assembly;

    private static IEnumerable<Type> PublicTypes => Library.GetExportedTypes();

    private const BindingFlags Declared =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    private static readonly string[] ForbiddenSuffixes = ["Manager", "Helper", "Coordinator", "Orchestrator", "Engine", "Util", "Utils", "Impl"];

    [Fact]
    public void No_type_name_has_a_forbidden_suffix()
    {
        List<string> offenders = PublicTypes
            .Where(type => ForbiddenSuffixes.Any(suffix => type.Name.EndsWith(suffix, StringComparison.Ordinal)))
            .Select(type => type.FullName!)
            .ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public void Every_async_enumerable_method_marks_enumerator_cancellation()
    {
        List<string> offenders = Methods()
            .Where(method => method.IsDefined(typeof(AsyncIteratorStateMachineAttribute), false))
            .Where(method => method.ReturnType.IsGenericType && method.ReturnType.GetGenericTypeDefinition() == typeof(IAsyncEnumerable<>))
            .Where(method => method.GetParameters().Any(parameter =>
                parameter.ParameterType == typeof(CancellationToken) && !parameter.IsDefined(typeof(EnumeratorCancellationAttribute), false)))
            .Select(Describe)
            .ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public void Every_task_returning_public_method_takes_a_cancellation_token_last()
    {
        List<string> offenders = PublicTypes
            .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            .Where(method => !method.IsSpecialName && ReturnsTask(method.ReturnType))
            .Where(method => method.Name is not "DisposeAsync")
            .Where(method => method.GetParameters() is not [.., { ParameterType: var last }] || last != typeof(CancellationToken))
            .Select(Describe)
            .ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public void Every_async_method_name_ends_in_async()
    {
        List<string> offenders = Methods()
            .Where(method => method.IsDefined(typeof(AsyncStateMachineAttribute), false) || method.IsDefined(typeof(AsyncIteratorStateMachineAttribute), false))
            .Where(method => !method.Name.Contains('<', StringComparison.Ordinal))
            .Where(method => !method.Name.EndsWith("Async", StringComparison.Ordinal))
            .Select(Describe)
            .ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public void Logger_message_event_ids_are_unique_across_the_assembly()
    {
        List<(MethodInfo Method, LoggerMessageAttribute Attribute)> messages = Library.GetTypes()
            .SelectMany(type => type.GetMethods(Declared))
            .Select(method => (Method: method, Attribute: method.GetCustomAttribute<LoggerMessageAttribute>()))
            .Where(entry => entry.Attribute is not null)
            .Select(entry => (entry.Method, entry.Attribute!))
            .ToList();
        Assert.NotEmpty(messages);

        List<string> duplicates = messages
            .GroupBy(entry => entry.Attribute.EventId)
            .Where(group => group.Count() > 1)
            .Select(group => $"{group.Key}: {string.Join(", ", group.Select(entry => Describe(entry.Method)))}")
            .ToList();

        Assert.Empty(duplicates);
    }

    [Fact]
    public void Public_types_declare_no_events()
    {
        List<string> offenders = PublicTypes
            .SelectMany(type => type.GetEvents())
            .Select(@event => $"{@event.DeclaringType!.FullName}.{@event.Name}")
            .ToList();

        Assert.Empty(offenders);
    }

    // "Native interfaces implemented all the way down" (CLAUDE.md): a public value that writes or reads text in UTF-16
    // does so in UTF-8 too, as the BCL's own numbers do -- the writers its text ends up in (JSON, HTTP, the exporters)
    // are UTF-8. A new value type that implements one pair and not the other is named here.
    [Fact]
    public void Every_text_value_speaks_both_encodings()
    {
        static bool Has(Type[] interfaces, Type open) => interfaces.Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == open);
        List<string> offenders = [];
        foreach (Type type in PublicTypes.Where(type => type.IsValueType && !type.IsEnum))   // an enum keeps System.Enum's pair, which is UTF-16 only
        {
            Type[] interfaces = type.GetInterfaces();
            if (interfaces.Contains(typeof(ISpanFormattable)) && !interfaces.Contains(typeof(IUtf8SpanFormattable)))
                offenders.Add($"{type.FullName}: ISpanFormattable without IUtf8SpanFormattable");
            if (Has(interfaces, typeof(ISpanParsable<>)) && !Has(interfaces, typeof(IUtf8SpanParsable<>)))
                offenders.Add($"{type.FullName}: ISpanParsable without IUtf8SpanParsable");
        }

        Assert.Empty(offenders);
    }

    [Fact]
    public void Interfaces_and_type_parameters_are_prefixed()
    {
        List<string> offenders = [];
        foreach (Type type in PublicTypes)
        {
            if (type.IsInterface && !(type.Name.Length > 1 && type.Name[0] == 'I' && char.IsUpper(type.Name[1])))
                offenders.Add(type.FullName!);
            IEnumerable<Type> parameters = type.IsGenericTypeDefinition ? type.GetGenericArguments() : [];
            parameters = parameters.Concat(type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .Where(method => method.IsGenericMethodDefinition)
                .SelectMany(method => method.GetGenericArguments()));
            foreach (Type parameter in parameters)
                if (!(parameter.Name[0] == 'T' && (parameter.Name.Length == 1 || char.IsUpper(parameter.Name[1]))))
                    offenders.Add($"{type.FullName}<{parameter.Name}>");
        }

        Assert.Empty(offenders);
    }

    private static IEnumerable<MethodInfo> Methods()
        => Library.GetTypes()
            .Where(type => !type.IsDefined(typeof(CompilerGeneratedAttribute), false))
            .SelectMany(type => type.GetMethods(Declared));

    private static bool ReturnsTask(Type type)
        => type == typeof(Task) || type == typeof(ValueTask)
           || (type.IsGenericType && (type.GetGenericTypeDefinition() == typeof(Task<>) || type.GetGenericTypeDefinition() == typeof(ValueTask<>)));

    private static string Describe(MethodInfo method)
        => $"{method.DeclaringType!.Name}.{method.Name}({string.Join(", ", method.GetParameters().Select(parameter => parameter.ParameterType.ToString()))})";
}
