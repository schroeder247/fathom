// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Fathom.Snmp;
using Fathom.Tests;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// The suite validates the design against the general C# design philosophy (Part IX.7; applied in <c>docs/PHILOSOPHY-APPLIED.md</c>): one test per
/// rule, named as the sentence it enforces, failing with the members that break it. A rule the build already
/// makes an error (CS8425, CA1848, CS1591, IDE1006 …) is not repeated here; a rule that needs the running
/// program (a validated container) or a whole-assembly view (event ids) is.
/// </summary>
public sealed partial class DesignConformanceTests
{
    private static readonly Assembly Library = typeof(FathomScope).Assembly;

    private static IEnumerable<Type> PublicTypes => Library.GetExportedTypes();

    private const BindingFlags Declared =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    // General III.5. The one exemption is listed here, with its reason.
    private static readonly IReadOnlyDictionary<string, string> SuffixExemptions = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["UsmEngine"] = "RFC 3411 §3.1's own noun for the SNMP engine",
    };

    private static readonly string[] ForbiddenSuffixes = ["Manager", "Helper", "Coordinator", "Orchestrator", "Engine", "Util", "Utils", "Impl"];

    [Fact]
    public void No_type_name_has_a_forbidden_suffix()
    {
        List<string> offenders = PublicTypes
            .Where(type => !SuffixExemptions.ContainsKey(type.Name))
            .Where(type => ForbiddenSuffixes.Any(suffix => type.Name.EndsWith(suffix, StringComparison.Ordinal)))
            .Select(type => type.FullName!)
            .ToList();

        Assert.Empty(offenders);
    }

    // PHILOSOPHY's Census audit. A reader's program opens with `using Fathom; using Fathom.Snmp;`, as every page
    // tells it to, so a public name declared in two of those namespaces is CS0104 at every unqualified use. Every
    // caller then has to write the namespace. The library cannot see this itself: its own code sits inside
    // `namespace Fathom.*`, where the enclosing namespace wins. `Fathom.Snmp.SnmpNotifications` hid
    // `Fathom.SnmpNotifications.Trap` that way from the samples and the docs. The assemblies here are the three
    // layers those two usings span.
    [Fact]
    public void No_public_type_name_is_declared_in_two_Fathom_namespaces()
    {
        List<string> offenders = new[] { typeof(Fathom.Asn.AsnTag).Assembly, typeof(Oid).Assembly, Library }
            .SelectMany(assembly => assembly.GetExportedTypes())
            .Where(type => !type.IsNested)
            .GroupBy(type => type.Name, StringComparer.Ordinal)
            .Where(sameName => sameName.Select(type => type.Namespace).Distinct(StringComparer.Ordinal).Count() > 1)
            .Select(sameName => $"{sameName.Key}: {string.Join(", ", sameName.Select(type => type.FullName).Order(StringComparer.Ordinal))}")
            .ToList();

        Assert.Empty(offenders);
    }

    // CONVENTIONS §0a and PHILOSOPHY-APPLIED §7.1: every clock read goes through a TimeProvider, so a test can
    // time-travel it with FakeTimeProvider and a reader finds one clock, not five. The BCL's own readers
    // (DateTime.Now, Stopwatch, Environment.TickCount) are what TimeProvider.System wraps; library code names that
    // instead. A line's comment is not code, so it may still name them.
    [Fact]
    public void Library_code_reads_the_clock_only_through_a_time_provider()
    {
        string source = Path.Combine(Repository.Root, "src");
        string separator = Path.DirectorySeparatorChar.ToString();
        List<string> offenders = [.. Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{separator}obj{separator}", StringComparison.Ordinal) && !file.Contains($"{separator}bin{separator}", StringComparison.Ordinal))
            .SelectMany(file => File.ReadLines(file).Select((line, index) => (file, line: index + 1, code: line.Split("//", 2)[0])))
            .Where(site => ClockRead().IsMatch(site.code))
            .Select(site => $"{Path.GetRelativePath(Repository.Root, site.file).Replace('\\', '/')}:{site.line}: {site.code.Trim()}")];

        Assert.True(offenders.Count == 0, "read the clock through a TimeProvider (TimeProvider.System where none is injected):\n  " + string.Join("\n  ", offenders));
    }

    [GeneratedRegex(@"\b(?:DateTime|DateTimeOffset)\.(?:UtcNow|Now|Today)\b|\bStopwatch\.(?:GetTimestamp|GetElapsedTime|StartNew)\b|\bnew\s+Stopwatch\b|\bEnvironment\.TickCount(?:64)?\b")]
    private static partial Regex ClockRead();

    // PHILOSOPHY's Collection audit, and §7.1's [CollectionBuilder] row: a collection a caller can build from its
    // elements -- a public constructor whose first parameter is the elements, the rest optional -- takes a collection
    // expression too, as the BCL's immutable collections do, so `[a, b]` builds it where a list literal would.
    [Fact]
    public void Every_collection_a_caller_builds_takes_a_collection_expression()
    {
        List<string> offenders = new[] { typeof(Fathom.Asn.AsnTag).Assembly, typeof(Oid).Assembly, Library }
            .SelectMany(assembly => assembly.GetExportedTypes())
            .Where(type => !type.IsAbstract && !type.IsDefined(typeof(CollectionBuilderAttribute), false))
            .Where(type => ElementType(type) is { } element && type.GetConstructors().Any(constructor =>
                constructor.GetParameters() is [var first, .. var rest]
                && first.ParameterType.IsGenericType && first.ParameterType.GetGenericTypeDefinition() == typeof(IEnumerable<>)
                && first.ParameterType.GetGenericArguments()[0] == element
                && rest.All(parameter => parameter.IsOptional)))
            .Select(type => type.FullName!)
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.Empty(offenders);

        // And the builder builds: an expression the compiler lowers to Create, read back.
        SnmpMib mib = [.. SnmpMib.Default.Take(3)];
        FathomScopeCollection none = [];
        Assert.Equal(SnmpMib.Default.Take(3), mib);
        Assert.Empty(none);

        static Type? ElementType(Type type) => type.GetInterfaces()
            .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))?.GetGenericArguments()[0];
    }

    // The three layers a reader's program compiles against, as the namespace-collision row reads them.
    private static IEnumerable<Assembly> Layers => [typeof(Fathom.Asn.AsnTag).Assembly, typeof(Oid).Assembly, Library];

    // §7.2's five rows (general Part IX.7), each over the three layers a reader's program compiles against.

    // A keyed indexer has a sibling that does not throw, as Dictionary's has TryGetValue: an indexer that answers null
    // for a missing key (IConfiguration's shape) is its own; otherwise TryGet*(key, out value), or a lookup that takes
    // the key and answers null (List<T>.Find's shape). An int indexer is a list's, and a missing index is a bug.
    [Fact]
    public void Every_keyed_indexer_has_a_lookup_that_does_not_throw()
    {
        var nullability = new NullabilityInfoContext();
        List<string> offenders = [.. Layers.SelectMany(assembly => assembly.GetExportedTypes())
            .SelectMany(type => type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(indexer => indexer.GetIndexParameters() is [var key] && key.ParameterType != typeof(int) && key.ParameterType != typeof(Index) && key.ParameterType != typeof(Range))
                .Where(indexer => nullability.Create(indexer).ReadState != NullabilityState.Nullable && !type.GetMethods(BindingFlags.Public | BindingFlags.Instance).Any(method =>
                    method.GetParameters() is [var k, ..] && k.ParameterType == indexer.GetIndexParameters()[0].ParameterType
                    && ((method.Name.StartsWith("TryGet", StringComparison.Ordinal) && method.GetParameters() is [_, { IsOut: true }])
                        || (method.GetParameters().Length == 1 && nullability.Create(method.ReturnParameter).ReadState == NullabilityState.Nullable
                            && indexer.PropertyType.IsAssignableFrom(method.ReturnType)))))
                .Select(indexer => $"{type.FullName}[{indexer.GetIndexParameters()[0].ParameterType.Name}]"))];

        Assert.Empty(offenders);
    }

    // A public class is sealed, abstract or static, or its own assembly derives from it: open for inheritance by a
    // decision the code itself shows (FathomScope is the base of every node), never by omission.
    [Fact]
    public void Every_open_class_is_one_its_assembly_derives_from()
    {
        List<string> offenders = [.. Layers.SelectMany(assembly => assembly.GetExportedTypes()
                .Where(type => type.IsClass && !type.IsSealed && !type.IsAbstract && !typeof(Delegate).IsAssignableFrom(type))
                .Where(open => !assembly.GetTypes().Any(other => other != open && other.BaseType is { } parent
                    && (parent == open || (parent.IsGenericType && parent.GetGenericTypeDefinition() == open))))
                .Select(type => type.FullName!))];

        Assert.Empty(offenders);
    }

    // No public member takes or returns a mutable concrete collection: the surface says IEnumerable/IReadOnly*, or an
    // SDK collection, so what a caller hands over is not changed under it and what it gets back is not a shared list.
    [Fact]
    public void No_public_member_takes_or_returns_a_mutable_collection()
    {
        Type[] mutable = [typeof(List<>), typeof(Dictionary<,>), typeof(HashSet<>), typeof(SortedSet<>), typeof(SortedDictionary<,>), typeof(Queue<>), typeof(Stack<>), typeof(LinkedList<>)];
        bool Mutable(Type type) => type.IsGenericType && mutable.Contains(type.GetGenericTypeDefinition());
        List<string> offenders = [];
        foreach (Type type in Layers.SelectMany(assembly => assembly.GetExportedTypes()))
        {
            const BindingFlags Surface = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            offenders.AddRange(type.GetConstructors().SelectMany(c => c.GetParameters()).Where(p => Mutable(p.ParameterType)).Select(p => $"{type.FullName}..ctor({p.Name})"));
            foreach (MethodInfo method in type.GetMethods(Surface).Where(method => !method.IsSpecialName))
            {
                if (Mutable(method.ReturnType)) offenders.Add($"{type.FullName}.{method.Name} returns {method.ReturnType.Name}");
                offenders.AddRange(method.GetParameters().Where(p => Mutable(p.ParameterType)).Select(p => $"{type.FullName}.{method.Name}({p.Name})"));
            }
            offenders.AddRange(type.GetProperties(Surface).Where(p => Mutable(p.PropertyType)).Select(p => $"{type.FullName}.{p.Name}"));
        }

        Assert.Empty(offenders);
    }

    // No mutable static state, save the two shapes CONVENTIONS §3 allows for facts about code: a frozen snapshot
    // published by a volatile write (FathomSecrets' keys), with any mutable registry beside it guarded by a Lock; and the
    // counter that numbers a ConditionalWeakTable's keys (the composition's corpus identities). Anything else static
    // and writable is a global a test cannot isolate.
    [Fact]
    public void No_static_state_but_snapshots_and_weak_identity()
    {
        static bool Snapshot(FieldInfo field) => field.GetRequiredCustomModifiers().Contains(typeof(IsVolatile))
            && (field.FieldType.Namespace is "System.Collections.Frozen" or "System.Collections.Immutable");
        static bool Statics(Type type, Func<Type, bool> kind) => type.GetFields(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly)
            .Any(field => field.IsInitOnly && kind(field.FieldType));
        Type[] mutable = [typeof(List<>), typeof(Dictionary<,>), typeof(HashSet<>)];

        // Fathom's own types: a run with coverage on injects the collector's tracker types, statics and all, into the
        // assemblies it instruments, and they are the collector's state, not the SDK's.
        List<string> offenders = [.. Layers.SelectMany(assembly => assembly.GetTypes())
            .Where(type => !type.IsDefined(typeof(CompilerGeneratedAttribute), false) && type.Namespace?.StartsWith("Fathom", StringComparison.Ordinal) == true)
            .SelectMany(type => type.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                .Where(field => !field.IsLiteral && !field.IsDefined(typeof(CompilerGeneratedAttribute), false))
                .Where(field => field.IsInitOnly
                    ? field.FieldType.IsGenericType && mutable.Contains(field.FieldType.GetGenericTypeDefinition()) && !Statics(type, t => t == typeof(Lock))
                    : !Snapshot(field) && !((field.FieldType == typeof(long) || field.FieldType == typeof(int))
                        && Statics(type, t => t.IsGenericType && t.GetGenericTypeDefinition() == typeof(ConditionalWeakTable<,>))))
                .Select(field => $"{type.FullName}.{field.Name}"))];

        Assert.Empty(offenders);
    }

    // Every layer a reader compiles against is trimmable and AOT-safe: IsAotCompatible in its project stamps
    // AssemblyMetadata("IsTrimmable", "True"), and the analyzers it turns on have already run over it.
    [Fact]
    public void Every_layer_is_trimmable()
    {
        List<string> offenders = [.. Layers
            .Where(assembly => !assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Any(metadata => metadata is { Key: "IsTrimmable", Value: "True" }))
            .Select(assembly => assembly.GetName().Name!)];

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
            .Where(method => method.Name is not "DisposeAsync")                       // IAsyncDisposable's shape is the BCL's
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
            .Where(method => !method.Name.Contains('<', StringComparison.Ordinal))       // lambdas and local functions
            .Where(method => method.Name is not "Main" && !method.Name.EndsWith("Async", StringComparison.Ordinal))
            .Select(Describe)
            .ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public void Logger_message_event_ids_are_unique_across_the_assembly()
    {
        List<(MethodInfo Method, LoggerMessageAttribute Attribute)> messages = LoggerMessages(Library).ToList();
        Assert.NotEmpty(messages);

        List<string> duplicates = messages
            .GroupBy(entry => entry.Attribute.EventId)
            .Where(group => group.Count() > 1)
            .Select(group => $"{group.Key}: {string.Join(", ", group.Select(entry => Describe(entry.Method)))}")
            .ToList();

        Assert.Empty(duplicates);
    }

    [Fact]
    public void The_event_id_catalogue_is_generated_from_the_attributes()
    {
        string rendered = RenderEventIds(Library, typeof(Oid).Assembly);
        string path = Path.Combine(Repository.Root, "docs", "EVENT-IDS.md");
        if (Environment.GetEnvironmentVariable("FATHOM_WRITE_EVENT_IDS") == "1") File.WriteAllText(path, rendered);
        string actual = File.ReadAllText(path).ReplaceLineEndings("\n");

        Assert.True(rendered == actual, "docs/EVENT-IDS.md does not match the [LoggerMessage] attributes; re-render it with FATHOM_WRITE_EVENT_IDS=1 and review the diff. It must read:\n\n" + rendered);
    }

    /// <summary>
    /// <b>One SMI parser, compiled into two assemblies.</b> <c>Fathom.Snmp.Mib.Generator</c> reads real
    /// <c>.mib</c> modules at build time with the same parser the corpus uses at run time (applied §5.9u),
    /// and that sharing is the entire reason a module cannot disagree with the types generated from it.
    /// </summary>
    /// <remarks>
    /// A copy of the parser inside the generator would compile, pass every test, and quietly restore the
    /// second-model-beside-the-model that retiring the <c>.mibgen.tsv</c> descriptor deleted — drifting only
    /// once someone fixed a parse bug in one of them. Nothing else in the build would notice, so this does:
    /// the type may be declared exactly once, and the generator must reach it by source link.
    /// </remarks>
    [Fact]
    public void One_smi_parser_serves_both_compile_time_and_run_time()
    {
        string root = Repository.Root;

        string[] declarations = [.. Directory
            .EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(file => File.ReadAllText(file).Contains("class SmiParser", StringComparison.Ordinal))
            .Select(file => Path.GetRelativePath(root, file))];

        Assert.Equal(["src/Fathom.Snmp.Core/SmiParser.cs".Replace('/', Path.DirectorySeparatorChar)], declarations);

        string project = File.ReadAllText(Path.Combine(root, "src", "Fathom.Snmp.Mib.Generator", "Fathom.Snmp.Mib.Generator.csproj"));
        Assert.Contains("../Fathom.Snmp.Core/SmiParser.cs", project, StringComparison.Ordinal);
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

    /// <summary>Every public <c>Add*</c> extension over <see cref="IServiceCollection"/>, by its signature.</summary>
    public static TheoryData<string> AddExtensions => new(Verbs().Select(Describe));

    [Theory]
    [MemberData(nameof(AddExtensions))]
    public void Every_add_extension_builds_a_validated_container(string verb)
    {
        MethodInfo method = Verbs().Single(candidate => Describe(candidate) == verb);
        var services = new ServiceCollection();
        object?[] arguments = [services, .. method.GetParameters().Skip(1).Select(Synthesize)];

        method.Invoke(null, arguments);
        using ServiceProvider provider = services.BuildValidated();   // ValidateScopes + ValidateOnBuild

        Assert.NotNull(provider);
    }

    [Theory]
    [MemberData(nameof(AddExtensions))]
    public void Every_add_extension_registers_the_graph_validator(string verb)
    {
        MethodInfo method = Verbs().Single(candidate => Describe(candidate) == verb);
        var services = new ServiceCollection();
        object?[] arguments = [services, .. method.GetParameters().Skip(1).Select(Synthesize)];

        method.Invoke(null, arguments);

        Assert.Contains(services, descriptor => descriptor.ServiceType == typeof(IValidateOptions<FathomConfiguration>));
    }

    /// <summary>The generic verb, over a concrete sink: it registers the graph validator and builds a validated container like every other.</summary>
    [Fact]
    public void The_sink_verb_registers_the_graph_validator_and_builds_a_validated_container()
    {
        var services = new ServiceCollection();

        services.AddFathomSink<FathomLogSink>();
        using ServiceProvider provider = services.BuildValidated();

        Assert.Contains(services, descriptor => descriptor.ServiceType == typeof(IValidateOptions<FathomConfiguration>));
        Assert.Equal("log", Assert.Single(provider.GetServices<FathomSinkKind>()).Kind);
    }

    /// <summary>The generic client verb, over a module the SDK ships: the same two facts as every other verb.</summary>
    [Fact]
    public void The_client_verb_registers_the_graph_validator_and_builds_a_validated_container()
    {
        var services = new ServiceCollection();

        services.AddSnmpClient<Fathom.Mibs.SnmpV2Mib.Client>();
        using ServiceProvider provider = services.BuildValidated();

        Assert.Contains(services, descriptor => descriptor.ServiceType == typeof(IValidateOptions<FathomConfiguration>));
    }

    // ---- the reflection beneath the rules ----

    private static IEnumerable<MethodInfo> Methods()
        => Library.GetTypes()
            .Where(type => !type.IsDefined(typeof(CompilerGeneratedAttribute), false))
            .SelectMany(type => type.GetMethods(Declared));

    private static IEnumerable<MethodInfo> Verbs()
        => PublicTypes
            .Where(type => type.IsAbstract && type.IsSealed)                              // static classes
            .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
            // A generic verb (AddFathomSink<TSink>) cannot be invoked as its open definition; it has a conformance
            // fact of its own below, over a concrete sink.
            .Where(method => !method.IsGenericMethodDefinition)
            .Where(method => method.IsDefined(typeof(ExtensionAttribute), false)
                             && method.Name.StartsWith("Add", StringComparison.Ordinal)
                             && method.GetParameters() is [{ ParameterType: var receiver }, ..] && receiver == typeof(IServiceCollection));

    private static bool ReturnsTask(Type type)
        => type == typeof(Task) || type == typeof(ValueTask)
           || (type.IsGenericType && (type.GetGenericTypeDefinition() == typeof(Task<>) || type.GetGenericTypeDefinition() == typeof(ValueTask<>)));

    private static string Describe(MethodInfo method)
        => $"{method.DeclaringType!.Name}.{method.Name}({string.Join(", ", method.GetParameters().Skip(method.IsDefined(typeof(ExtensionAttribute), false) ? 1 : 0).Select(parameter => parameter.ParameterType.ToString()))})";

    // An argument for a verb, synthesised from its type alone: the container is validated, never used, so the
    // values only have to be well-formed — the same trick a DI container plays when it validates on build.
    private static object? Synthesize(ParameterInfo parameter)
    {
        Type type = parameter.ParameterType;
        if (parameter.HasDefaultValue) return parameter.DefaultValue;
        if (type == typeof(string)) return "conformance";
        if (type.IsAssignableFrom(typeof(IConfigurationRoot))) return new ConfigurationBuilder().Build();
        if (typeof(Delegate).IsAssignableFrom(type))
        {
            MethodInfo invoke = type.GetMethod("Invoke")!;
            ParameterExpression[] parameters = invoke.GetParameters().Select(p => Expression.Parameter(p.ParameterType, p.Name)).ToArray();
            Expression body = invoke.ReturnType == typeof(void) ? Expression.Empty() : Expression.Default(invoke.ReturnType);
            return Expression.Lambda(type, body, parameters).Compile();
        }
        throw new NotSupportedException($"no synthesis for a {type} argument — extend Synthesize when a verb grows one");
    }

    private static IEnumerable<(MethodInfo Method, LoggerMessageAttribute Attribute)> LoggerMessages(Assembly assembly)
        => assembly.GetTypes()
            .SelectMany(type => type.GetMethods(Declared))
            .Select(method => (Method: method, Attribute: method.GetCustomAttribute<LoggerMessageAttribute>()))
            .Where(entry => entry.Attribute is not null)
            .Select(entry => (entry.Method, entry.Attribute!));

    private static string RenderEventIds(params Assembly[] assemblies)
    {
        var text = new System.Text.StringBuilder();
        text.Append("# Event ids\n\n");
        text.Append("Generated from every `[LoggerMessage]` in Fathom.Snmp.Core and Fathom.Snmp.Wire. ");
        text.Append("`DesignConformanceTests.The_event_id_catalogue_is_generated_from_the_attributes` renders this table from the ");
        text.Append("attributes and diffs it against this file, so the catalogue cannot rot (general VIII.1). ");
        text.Append("Blocks: 10xx reads and polls, 11xx the wire and v3/USM, 13xx the exchange (the socket), 15xx notifications, 16xx listener, 20xx MIB import.\n\n");
        text.Append("| Assembly | Id | Level | Method | Message |\n| --- | --- | --- | --- | --- |\n");
        foreach (Assembly assembly in assemblies.OrderBy(a => a.GetName().Name, StringComparer.Ordinal))
            foreach ((MethodInfo method, LoggerMessageAttribute attribute) in LoggerMessages(assembly).OrderBy(entry => entry.Attribute.EventId))
                text.Append($"| {assembly.GetName().Name} | {attribute.EventId} | {attribute.Level} | `{method.DeclaringType!.Name}.{method.Name}` | `{attribute.Message}` |\n");
        return text.ToString();
    }

}
