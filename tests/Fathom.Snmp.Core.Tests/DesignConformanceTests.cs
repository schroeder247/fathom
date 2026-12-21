// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Buffers.Binary;
using System.CodeDom.Compiler;
using System.Collections.Frozen;
using System.Linq.Expressions;
using System.Reflection;
using System.Reflection.Emit;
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
/// The suite validates the design against the general C# design philosophy (Part IX.7; applied in <c>design/PHILOSOPHY-APPLIED.md</c>): one test per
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

    // General III.5. Each exemption is listed here, with its reason.
    private static readonly IReadOnlyDictionary<string, string> SuffixExemptions = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["UsmEngine"] = "RFC 3411 §3.1's own noun for the SNMP engine",
        ["SnmpEngine"] = "RFC 3411 §3.1.1: the SNMP engine itself, one per SNMP entity, which every channel, sender and receiver sits on",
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

    // The layer fences. src/Fathom.Snmp.Core/Parts holds the SNMP parts -- channels, codecs, sockets, MIBs, the agent
    // and notification applications, the resilience pieces. Hosting, above them, is what a process that talks to devices
    // stands on: the options graph and its one settling walk, the channel factory, keyed channels and clients, AddSnmp.
    // The rest of the folder is the environment: the tree, the plane, watches and sinks, AddFathom. A file that names a
    // type declared only in a layer above its own ties that layer to what composes it, so the package split cannot happen
    // without untangling it again; this keeps each line drawn. A cref counts (it will not resolve once the layers are
    // separate assemblies); a comment or a <c> does not.
    [Theory]
    [InlineData("Parts", "FathomConfiguration")]
    [InlineData("Hosting", "FathomEnvironments")]
    public void Each_layer_names_nothing_declared_above_it(string layer, string declaredAbove)
    {
        string[] layers = ["Parts", "Hosting"];
        string core = Path.Combine(Repository.Root, "src", "Fathom.Snmp.Core");
        string separator = Path.DirectorySeparatorChar.ToString();
        string[] files = [.. Directory.EnumerateFiles(core, "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{separator}obj{separator}", StringComparison.Ordinal) && !file.Contains($"{separator}bin{separator}", StringComparison.Ordinal))];
        // A file's layer is the first folder beneath the project, when it names one; anything else is the top.
        int LayerOf(string file) => Array.IndexOf(layers, Path.GetRelativePath(core, file).Split(Path.DirectorySeparatorChar)[0]) is var at and >= 0 ? at : layers.Length;
        int level = Array.IndexOf(layers, layer);

        ILookup<bool, string> declared = files
            .SelectMany(file => TopLevelDeclaration().Matches(File.ReadAllText(file)).Select(match => (atOrBelow: LayerOf(file) <= level, name: match.Groups["name"].Value)))
            .ToLookup(declaration => declaration.atOrBelow, declaration => declaration.name);
        HashSet<string> above = [.. declared[false].Except(declared[true], StringComparer.Ordinal)];
        Assert.Contains(files, file => LayerOf(file) == level);
        Assert.Contains(declaredAbove, above);

        List<string> offenders = [.. files
            .Where(file => LayerOf(file) == level)
            .SelectMany(file => File.ReadLines(file).Select((line, index) => (file, line: index + 1, code: line.TrimStart().StartsWith("///", StringComparison.Ordinal)
                ? string.Join(' ', Cref().Matches(line).Select(match => match.Groups[1].Value))
                : StringLiteral().Replace(line, "\"\"").Split("//", 2)[0])))
            .SelectMany(site => Identifier().Matches(site.code).Select(match => match.Value).Where(above.Contains).Distinct()
                .Select(name => $"{Path.GetRelativePath(Repository.Root, site.file).Replace('\\', '/')}:{site.line}: {name}"))];

        Assert.True(offenders.Count == 0, $"a file in {layer} names a type declared above it (move the type down, or the member up):\n  " + string.Join("\n  ", offenders));
    }

    [GeneratedRegex(@"^(?:\[[^\]\n]*\]\s*)*(?:(?:public|internal|sealed|static|abstract|partial|readonly|ref|file|unsafe)\s+)*(?:class|struct|interface|enum|record(?:\s+struct|\s+class)?|delegate\s+[\w<>\[\],.? ]+?)\s+(?<name>\w+)", RegexOptions.Multiline)]
    private static partial Regex TopLevelDeclaration();

    [GeneratedRegex("cref=\"([^\"]*)\"")]
    private static partial Regex Cref();

    [GeneratedRegex(@"""(?:[^""\\\n]|\\.)*""")]
    private static partial Regex StringLiteral();

    [GeneratedRegex(@"\b[A-Z]\w*\b")]
    private static partial Regex Identifier();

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

    // PHILOSOPHY-APPLIED §7.1: every lock is a System.Threading.Lock, in every assembly the SDK ships (each one logs, so
    // LoggingAssemblies finds them all). A lock statement over anything else -- the list it guards, an object -- compiles
    // to Monitor.Enter, so the method's IL names Monitor where its source reads like any other lock; the IL is where this
    // looks. What Microsoft's generators emit into an assembly (the options validator's attribute copies) is theirs.
    [Fact]
    public void Every_lock_is_a_System_Threading_Lock()
    {
        static bool Microsofts(Type type) => type.GetCustomAttribute<GeneratedCodeAttribute>()?.Tool?.StartsWith("Microsoft.", StringComparison.Ordinal) == true;

        List<string> offenders = [.. LoggingAssemblies().SelectMany(assembly => assembly.GetTypes())
            .Where(type => !Microsofts(type))
            .SelectMany(type => type.GetMethods(Declared).Cast<MethodBase>().Concat(type.GetConstructors(Declared)))
            .Where(method => Calls(method).Any(called => called.DeclaringType == typeof(Monitor)))
            .Select(method => $"{method.DeclaringType!.FullName}.{method.Name}")
            .Distinct()];

        Assert.True(offenders.Count == 0, "lock a System.Threading.Lock beside what it guards, not the thing itself:\n  " + string.Join("\n  ", offenders));
    }

    private static readonly FrozenDictionary<short, OpCode> OpCodesByValue = typeof(OpCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(field => (OpCode)field.GetValue(null)!)
        .ToFrozenDictionary(code => code.Value);

    /// <summary>The methods a method's IL calls, read instruction by instruction with the BCL's own opcode table.</summary>
    private static IEnumerable<MethodBase> Calls(MethodBase method)
    {
        byte[]? il = method.GetMethodBody()?.GetILAsByteArray();
        if (il is null) yield break;
        Type[]? typeArguments = method.DeclaringType is { IsGenericType: true } type ? type.GetGenericArguments() : null;
        Type[]? methodArguments = method.IsGenericMethod ? method.GetGenericArguments() : null;
        for (int at = 0; at < il.Length;)
        {
            OpCode code = OpCodesByValue[il[at] == 0xFE ? unchecked((short)(0xFE00 | il[at + 1])) : il[at]];
            at += code.Size;
            if (code.OperandType == OperandType.InlineMethod)
                yield return method.Module.ResolveMethod(BinaryPrimitives.ReadInt32LittleEndian(il.AsSpan(at)), typeArguments, methodArguments)!;
            at += code.OperandType switch
            {
                OperandType.InlineNone => 0,
                OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                OperandType.InlineVar => 2,
                OperandType.InlineI8 or OperandType.InlineR => 8,
                OperandType.InlineSwitch => 4 + (4 * BinaryPrimitives.ReadInt32LittleEndian(il.AsSpan(at))),
                _ => 4,
            };
        }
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

    /// <summary>
    /// One id is one event across everything that logs: the catalogue, the diagnostics page and an operator's filter
    /// name an id without its assembly, so Wire's, Analysis's and Ldap's ids, which sit inside Core's ranges, are
    /// held to the same rule as Core's own.
    /// </summary>
    [Fact]
    public void Logger_message_event_ids_are_unique_across_every_assembly_that_logs()
    {
        List<(MethodInfo Method, LoggerMessageAttribute Attribute)> messages = LoggingAssemblies().SelectMany(LoggerMessages).ToList();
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
        string rendered = RenderEventIds();
        string path = Path.Combine(Repository.Root, "docs", "EVENT-IDS.md");
        if (Environment.GetEnvironmentVariable("FATHOM_WRITE_EVENT_IDS") == "1") File.WriteAllText(path, rendered);
        string actual = File.ReadAllText(path).ReplaceLineEndings("\n");

        Assert.True(rendered == actual, "docs/EVENT-IDS.md does not match the [LoggerMessage] attributes; re-render it with FATHOM_WRITE_EVENT_IDS=1 and review the diff. It must read:\n\n" + rendered);
    }

    /// <summary>
    /// <b>The diagnostics page shows the catalogue, block by block.</b> Each event table on
    /// <c>docfx/articles/reference/diagnostics.md</c> sits under a marker naming its block,
    /// <c>&lt;!-- event-ids: 10xx --&gt;</c>, and is the catalogue's rows in that block (an id's hundreds), each row as
    /// <c>docs/EVENT-IDS.md</c> has it. A table that differs, a block with events and no table, a marker naming a block
    /// with none, a block shown twice, and a ranges table that does not name every block, or names one with no events,
    /// all fail. <c>FATHOM_WRITE_EVENT_IDS=1</c> rewrites the tables; the headings and prose around them are the
    /// page's own.
    /// </summary>
    /// <remarks>
    /// The page kept its copy by hand, and by 2026-11-30 it lacked 1030, 1031 and 2010–2017 while carrying
    /// Fathom.Snmp.Ldap's 1700–1703, which the catalogue did not cover. Rendered and diffed rather than pulled in with a
    /// DocFX <c>[!INCLUDE]</c>, for three reasons. It is how every derived page on the site is already kept
    /// (<c>SnippetTests</c>, <c>MirroredPageTests</c>; DOCS-PLAN §4 and §7), and no page includes another. An include
    /// renders only on the site, so on GitHub the page would show the directive where its table belongs. And the page
    /// sets the catalogue out block by block under headings of its own, which a single included file cannot do.
    /// </remarks>
    [Fact]
    public void The_diagnostics_page_shows_the_catalogue_block_by_block()
    {
        ILookup<int, string> blocks = Catalogue(LoggingAssemblies()).ToLookup(entry => entry.Block, entry => entry.Row);
        string path = DiagnosticsPage;
        bool write = Environment.GetEnvironmentVariable("FATHOM_WRITE_EVENT_IDS") == "1";
        string text = File.ReadAllText(path).ReplaceLineEndings("\n");
        var shown = new HashSet<int>();
        var problems = new List<string>();

        string rewritten = EventTable().Replace(text, match =>
        {
            int block = int.Parse(match.Groups["block"].ValueSpan, provider: null);
            if (!shown.Add(block)) problems.Add($"{block}xx has two tables");
            if (!blocks.Contains(block))
            {
                problems.Add($"{block}xx is marked, but no [LoggerMessage] declares an id in it");
                return match.Value;
            }

            string table = EventTableHeader + string.Concat(blocks[block]);
            if (match.Groups["table"].Value != table) problems.Add($"{block}xx differs from the attributes; it must read:\n{table}");
            return match.Groups["head"].Value + table;
        });
        problems.AddRange(blocks.Select(block => block.Key).Where(block => !shown.Contains(block))
            .Select(block => $"{block}xx has events, and no table marked <!-- event-ids: {block}xx -->"));
        HashSet<int> ranged = [.. RangeRow().Matches(text).Select(row => int.Parse(row.Groups["block"].ValueSpan, provider: null))];
        problems.AddRange(blocks.Select(block => block.Key).Where(block => !ranged.Contains(block))
            .Select(block => $"{block}xx has events, and no row in the ranges table"));
        problems.AddRange(ranged.Where(block => !blocks.Contains(block))
            .Select(block => $"the ranges table has a row for {block}xx, but no [LoggerMessage] declares an id in it"));
        if (write && rewritten != text) File.WriteAllText(path, rewritten);

        if (write) problems.RemoveAll(problem => problem.Contains(" differs from the attributes;", StringComparison.Ordinal));
        Assert.True(problems.Count == 0, "the diagnostics page does not show the [LoggerMessage] attributes block by block; re-render its tables with FATHOM_WRITE_EVENT_IDS=1 and review the diff, and write any section or range row the problems name:\n  " + string.Join("\n  ", problems));
    }

    /// <summary>
    /// <b>Every warning and error the SDK logs is filed on the diagnostics page.</b> The page sorts failures into three
    /// lists, each under a marker naming its kind: <c>&lt;!-- failures: logged and thrown --&gt;</c>,
    /// <c>logged, not thrown</c> and <c>quietly degraded</c>. A bullet files the ids it opens with. Every
    /// <c>Warning</c> and <c>Error</c> the attributes declare must open a bullet on at least one list, no id may be filed
    /// as both thrown and not thrown, and every id a list names must be one the attributes declare.
    /// </summary>
    /// <remarks>
    /// Which list an event belongs on is what its call site does when the failure happens, which reflection cannot see,
    /// so the page holds the sorting and this asks only that nothing is left unsorted, sorted both ways, or named after
    /// it is gone. An event may sit on two lists when both are true of it: 1302 is dropped, and a sign of a spoofed reply.
    /// </remarks>
    [Fact]
    public void Every_warning_and_error_is_filed_on_the_diagnostics_page()
    {
        (MethodInfo Method, LoggerMessageAttribute Attribute)[] catalogue = [.. LoggingAssemblies().SelectMany(LoggerMessages)];
        string text = File.ReadAllText(DiagnosticsPage).ReplaceLineEndings("\n");
        (string Kind, int[] Filed, int[] Named)[] lists =
        [
            .. FailureList().Matches(text).Select(list => (
                list.Groups["kind"].Value,
                FiledIds().Matches(list.Groups["list"].Value).SelectMany(bullet => BoldId().Matches(bullet.Value)).Select(Id).ToArray(),
                BoldId().Matches(list.Groups["list"].Value).Select(Id).ToArray())),
        ];
        string[] kinds = ["logged and thrown", "logged, not thrown", "quietly degraded"];
        HashSet<int> filed = [.. lists.SelectMany(list => list.Filed)];
        HashSet<int> declared = [.. catalogue.Select(entry => entry.Attribute.EventId)];
        var problems = new List<string>();

        problems.AddRange(kinds.Except(lists.Select(list => list.Kind)).Select(kind => $"no list is marked <!-- failures: {kind} -->"));
        problems.AddRange(lists.Select(list => list.Kind).Except(kinds).Select(kind => $"<!-- failures: {kind} --> is no kind of list; the kinds are: {string.Join("; ", kinds)}"));
        problems.AddRange(catalogue
            .Where(entry => entry.Attribute.Level is LogLevel.Warning or LogLevel.Error or LogLevel.Critical)
            .Where(entry => !filed.Contains(entry.Attribute.EventId))
            .OrderBy(entry => entry.Attribute.EventId)
            .Select(entry => $"{entry.Attribute.EventId} ({entry.Attribute.Level}, `{entry.Method.DeclaringType!.Name}.{entry.Method.Name}`) is on none of the lists"));
        problems.AddRange(lists.Where(list => list.Kind == kinds[0]).SelectMany(list => list.Filed)
            .Intersect(lists.Where(list => list.Kind == kinds[1]).SelectMany(list => list.Filed))
            .Select(id => $"{id} is filed as both thrown and not thrown"));
        problems.AddRange(lists.SelectMany(list => list.Named).Where(id => !declared.Contains(id)).Distinct()
            .Select(id => $"**{id}** is named on a list, but no [LoggerMessage] declares it"));

        Assert.True(problems.Count == 0, "the diagnostics page's lists of failures do not match the [LoggerMessage] attributes; file each event on the list its call site earns:\n  " + string.Join("\n  ", problems));

        static int Id(Match match) => int.Parse(match.Groups["id"].ValueSpan, provider: null);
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

        Assert.Equal(["src/Fathom.Snmp.Core/Parts/SmiParser.cs".Replace('/', Path.DirectorySeparatorChar)], declarations);

        string project = File.ReadAllText(Path.Combine(root, "src", "Fathom.Snmp.Mib.Generator", "Fathom.Snmp.Mib.Generator.csproj"));
        Assert.Contains("../Fathom.Snmp.Core/Parts/SmiParser.cs", project, StringComparison.Ordinal);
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

    /// <summary>
    /// <b>Every assembly that logs:</b> each project under <c>src/</c> whose sources declare a <c>[LoggerMessage]</c>,
    /// loaded by its folder's name. The catalogue's two renderings and <c>EventIdCoverageTests</c> all read this one
    /// call, so they cannot disagree about what the SDK logs.
    /// </summary>
    /// <remarks>
    /// Found in the source tree rather than listed, because a list is what let the diagnostics page drift: the catalogue
    /// covered the two assemblies it named while Fathom.Snmp.Ldap and Fathom.Snmp.Analysis logged beside them, so the page carried
    /// Fathom.Snmp.Ldap's events by hand and Fathom.Snmp.Analysis's not at all. A project that starts logging fails here, by name,
    /// until this project references it, rather than going missing from the page.
    /// </remarks>
    internal static Assembly[] LoggingAssemblies()
    {
        string[] projects =
        [
            .. Directory.EnumerateDirectories(Path.Combine(Repository.Root, "src"))
                .Where(project => Directory.EnumerateFiles(project, "*.cs", SearchOption.AllDirectories)
                    .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                                && !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                    .Any(file => LoggerMessageDeclaration().IsMatch(File.ReadAllText(file))))
                .Select(project => Path.GetFileName(project))
                .Order(StringComparer.Ordinal),
        ];
        return [.. projects.Select(Load)];

        static Assembly Load(string name)
        {
            try { return Assembly.Load(name); }
            catch (FileNotFoundException missing)
            {
                throw new InvalidOperationException($"src/{name} declares [LoggerMessage] events, so the event catalogue renders them; reference src/{name}/{name}.csproj from Fathom.Snmp.Core.Tests", missing);
            }
        }
    }

    // The catalogue in id order: each event's block (its id's hundreds) and its row, the same row on every page that shows it.
    private static IEnumerable<(int Block, string Row)> Catalogue(IEnumerable<Assembly> logging)
        => logging
            .SelectMany(assembly => LoggerMessages(assembly).Select(entry => (Assembly: assembly.GetName().Name, entry.Method, entry.Attribute)))
            .OrderBy(entry => entry.Attribute.EventId)
            .Select(entry => (entry.Attribute.EventId / 100,
                $"| {entry.Assembly} | {entry.Attribute.EventId} | {entry.Attribute.Level} | `{entry.Method.DeclaringType!.Name}.{entry.Method.Name}` | `{entry.Attribute.Message}` |\n"));

    private const string EventTableHeader = "| Assembly | Id | Level | Method | Message |\n| --- | --- | --- | --- | --- |\n";

    private static string RenderEventIds()
    {
        Assembly[] logging = LoggingAssemblies();
        (int Block, string Row)[] catalogue = [.. Catalogue(logging)];
        var text = new System.Text.StringBuilder();
        text.Append("# Event ids\n\n");
        text.Append($"Generated from every `[LoggerMessage]` in {string.Join(", ", logging.Select(assembly => assembly.GetName().Name))}: the projects under `src/` that declare one. ");
        text.Append("`DesignConformanceTests.The_event_id_catalogue_is_generated_from_the_attributes` renders this table from the ");
        text.Append("attributes and diffs it against this file, so the catalogue cannot rot (general VIII.1). ");
        text.Append($"Blocks are an id's hundreds ({string.Join(", ", catalogue.Select(entry => entry.Block).Distinct().Select(block => $"{block}xx"))}). ");
        text.Append("The diagnostics page (`docfx/articles/reference/diagnostics.md`) shows these rows block by block and says what each block is for; ");
        text.Append("`DesignConformanceTests.The_diagnostics_page_shows_the_catalogue_block_by_block` diffs its tables the same way.\n\n");
        text.Append(EventTableHeader);
        foreach ((_, string row) in catalogue) text.Append(row);
        return text.ToString();
    }

    // A log method's declaration. A doc comment that mentions [LoggerMessage] has no parenthesis after it.
    [GeneratedRegex(@"\[LoggerMessage\(")]
    private static partial Regex LoggerMessageDeclaration();

    private static string DiagnosticsPage => Path.Combine(Repository.Root, "docfx", "articles", "reference", "diagnostics.md");

    // An event table on the diagnostics page: the marker naming its block, then every line of the table beneath it.
    [GeneratedRegex(@"(?<head><!-- event-ids: (?<block>\d+)xx -->\n)(?<table>(?:\|.*\n)*)")]
    private static partial Regex EventTable();

    // A row of the diagnostics page's ranges table, which opens with its block in bold: "| **10xx** | reads and polls ...".
    [GeneratedRegex(@"^\| \*\*(?<block>\d+)xx\*\* \|", RegexOptions.Multiline)]
    private static partial Regex RangeRow();

    // A list of failures on the diagnostics page: the marker naming its kind, then every bullet and continuation line.
    [GeneratedRegex(@"<!-- failures: (?<kind>[^>]+?) -->\n(?<list>(?:(?:- |  ).*\n)*)")]
    private static partial Regex FailureList();

    // The ids a bullet opens with, the ones it files: "- **1301**, **1302**, **1303** a reply that ...".
    [GeneratedRegex(@"^- \*\*\d+\*\*(?:, \*\*\d+\*\*)*", RegexOptions.Multiline)]
    private static partial Regex FiledIds();

    // An id as the lists write one, filed or referred to.
    [GeneratedRegex(@"\*\*(?<id>\d+)\*\*")]
    private static partial Regex BoldId();
}
