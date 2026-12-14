// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Management.Automation;
using System.Reflection;

namespace Fathom.PowerShell;

/// <summary>
/// <b>The SDK's typed reads, reached from a shell that has no generics.</b> A name resolves to a compiled handle
/// in the context's <see cref="MibTypes"/>; the read is then the SDK's own generic verb, closed over the handle's
/// type arguments — <see cref="SnmpTypedObjects.Keyed{TRow, TKey}"/>, <see cref="SnmpTypedObjects.Shape{TRow}"/>,
/// <c>GetValueAsync&lt;TGroup&gt;</c>, <c>SnapshotAsync&lt;TSnapshot&gt;</c> — so what the shell emits is exactly
/// what C# gets.
/// </summary>
/// <remarks>
/// Closing a generic method over a runtime type is the one adapter a non-generic caller needs (the BCL's own
/// <see cref="MethodInfo.MakeGenericMethod"/>); it restates nothing about binding, keying or ordering, which
/// stay the SDK's. Each closed method is made once per handle type.
/// </remarks>
internal static class SnmpCompiled
{
    private static readonly MethodInfo KeyedMethod = typeof(SnmpTypedObjects).GetMethod(nameof(SnmpTypedObjects.Keyed))!;
    private static readonly MethodInfo ShapeMethod = typeof(SnmpTypedObjects).GetMethod(nameof(SnmpTypedObjects.Shape))!;
    private static readonly MethodInfo GroupMethod = typeof(SnmpTypedObjects).GetMethods()
        .Single(m => m.Name == nameof(SnmpTypedObjects.GetValueAsync) && m.GetGenericArguments().Length == 1
            && m.GetParameters()[1].ParameterType.IsGenericType && m.GetParameters()[1].ParameterType.GetGenericTypeDefinition() == typeof(MibGroup<>));
    private static readonly MethodInfo SnapshotMethod = typeof(SnmpSnapshot).GetMethods()
        .Single(m => m.Name == nameof(SnmpSnapshot.SnapshotAsync) && m.IsGenericMethodDefinition && m.GetParameters()[0].ParameterType == typeof(ISnmpQueryable)
            && m.GetParameters()[1].ParameterType == typeof(IProgress<SnmpReadProgress>));

    private static readonly ConcurrentDictionary<(MethodInfo, Type), MethodInfo> Closed = new();

    private static MethodInfo Close(MethodInfo open, Type handle)
        => Closed.GetOrAdd((open, handle), static key => key.Item1.MakeGenericMethod(key.Item2.GetGenericArguments()));

    /// <summary>
    /// A walk shaped by the compiled table: an <c>IReadOnlyDictionary&lt;TKey, TRow&gt;</c> for a keyed table, an
    /// <c>IReadOnlyList&lt;TRow&gt;</c> otherwise — what <c>TableAsync</c> answers in C#.
    /// </summary>
    /// <param name="table">A <see cref="MibTable{TRow}"/> or <see cref="MibTable{TRow, TKey}"/>.</param>
    /// <param name="walk">What the agent returned.</param>
    public static object Shape(MibObject table, IEnumerable<SnmpVariableSample> walk)
    {
        Type handle = table.GetType();
        MethodInfo method = handle.GetGenericTypeDefinition() == typeof(MibTable<,>)
            ? Close(KeyedMethod, handle)
            : Close(ShapeMethod, handle);
        return Invoke(method, table, walk);
    }

    /// <summary>The rows of a shaped table, in index order: a keyed table's values, or the list itself.</summary>
    /// <param name="shaped">What <see cref="Shape"/> answered.</param>
    public static IEnumerable Rows(object shaped)
        => shaped.GetType().GetProperty("Values")?.GetValue(shaped) as IEnumerable ?? (IEnumerable)shaped;

    /// <summary>A group of scalars read with one GET, as its record: <c>GetValueAsync(SnmpV2Mib.System)</c>.</summary>
    /// <param name="source">What to read.</param>
    /// <param name="group">A <see cref="MibGroup{TGroup}"/>.</param>
    /// <param name="cancellationToken">Reaches the socket.</param>
    public static Task<object> GroupAsync(ISnmpQueryable source, MibObject group, CancellationToken cancellationToken)
        => AwaitAsync(Invoke(Close(GroupMethod, group.GetType()), source, group, cancellationToken));

    /// <summary>A module read whole into its compiled snapshot: <c>SnapshotAsync&lt;IfMib.Snapshot&gt;()</c>.</summary>
    /// <param name="source">What to read.</param>
    /// <param name="snapshot">The module's <c>Snapshot</c> type.</param>
    /// <param name="progress">Where the read reports its GET and walks.</param>
    /// <param name="cancellationToken">Reaches the socket.</param>
    public static Task<object> SnapshotAsync(ISnmpQueryable source, Type snapshot, IProgress<SnmpReadProgress>? progress, CancellationToken cancellationToken)
        => AwaitAsync(Invoke(Closed.GetOrAdd((SnapshotMethod, snapshot), static key => key.Item1.MakeGenericMethod(key.Item2)), source, progress, cancellationToken));

    private static object Invoke(MethodInfo method, params object?[] arguments)
    {
        try { return method.Invoke(null, arguments)!; }
        catch (TargetInvocationException thrown) when (thrown.InnerException is { } inner)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(inner).Throw();
            throw;
        }
    }

    // A ValueTask<T> of a T known only at run time: AsTask() is the BCL's own bridge, then its Result.
    private static async Task<object> AwaitAsync(object valueTask)
    {
        var task = (Task)valueTask.GetType().GetMethod(nameof(ValueTask.AsTask))!.Invoke(valueTask, null)!;
        await task.ConfigureAwait(false);
        return task.GetType().GetProperty(nameof(Task<>.Result))!.GetValue(task)!;
    }

    /// <summary>
    /// <b>A compiled record as the shell shows it: itself</b>, stamped with the device it came from. The base
    /// object is the SDK's record — <c>$row -is [Fathom.Mibs.IfMib+IfEntry]</c>, its properties typed, its enums
    /// enums — with one instance member, <c>Target</c>, the way a sample carries its target, so rows from many
    /// devices still say whose they are and <c>Export-Csv</c> writes the column.
    /// </summary>
    /// <param name="record">A row, a group record or a snapshot.</param>
    /// <param name="target">The device.</param>
    /// <param name="table">For a row, its table: the default view shows the INDEX columns and the first cells.</param>
    public static PSObject Stamped(object record, string target, MibObject? table = null)
    {
        var view = new PSObject(record);
        view.Properties.Add(new PSNoteProperty("Target", target));
        view.Members.Add(new PSMemberSet("PSStandardMembers",
            [new PSPropertySet("DefaultDisplayPropertySet", table is null ? Readable(record.GetType()) : Shown(record.GetType(), table))]));
        return view;
    }

    private static readonly ConcurrentDictionary<Type, Collection<string>> ReadableOf = new();

    /// <summary>
    /// The default view of a snapshot or a group record: the target and every value a person reads, in the record's order,
    /// but no OID (<c>sysObjectID</c>), which names a thing for a machine: the record keeps it, for <c>Select-Object</c>
    /// and <c>Format-List *</c>.
    /// </summary>
    private static Collection<string> Readable(Type record) => ReadableOf.GetOrAdd(record, type =>
        new Collection<string>([
            "Target",
            .. type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(property => property.DeclaringType == type && !IsOid(property.PropertyType))
                .Select(property => property.Name),
        ]));

    private static bool IsOid(Type type) => (Nullable.GetUnderlyingType(type) ?? type) == typeof(Fathom.Snmp.Oid);

    private static readonly ConcurrentDictionary<Type, Collection<string>> ShownOf = new();

    /// <summary>
    /// The default view of a row: the target, the INDEX columns the record carries, then cells in arc order, four
    /// in all — so PowerShell prints a table, as it did for the generic row. The rest are <c>Select-Object *</c>.
    /// </summary>
    private static Collection<string> Shown(Type row, MibObject table) => ShownOf.GetOrAdd(row, _ =>
    {
        // A property stands for the descriptor its [MibName] gives, or its own name with the first letter lowered.
        var byDescriptor = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (PropertyInfo property in row.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.DeclaringType != row) continue;
            string descriptor = property.GetCustomAttribute<MibNameAttribute>()?.Name ?? char.ToLowerInvariant(property.Name[0]) + property.Name[1..];
            byDescriptor[descriptor] = property.Name;
        }

        var index = (IReadOnlyList<MibIndexPart>)table.GetType().GetProperty(nameof(MibTable<>.Index))!.GetValue(table)!;
        var columns = (IReadOnlyList<MibObject>)table.GetType().GetProperty(nameof(MibTable<>.Columns))!.GetValue(table)!;
        var shown = new Collection<string> { "Target" };
        foreach (MibIndexPart part in index)
            if (shown.Count < 4 && byDescriptor.TryGetValue(part.Name, out string? name)) shown.Add(name);
        foreach (MibObject column in columns)
            if (shown.Count < 4 && byDescriptor.TryGetValue(column.Name, out string? name) && !shown.Contains(name) && !IsOid(row.GetProperty(name)!.PropertyType)) shown.Add(name);
        return shown;
    });
}
