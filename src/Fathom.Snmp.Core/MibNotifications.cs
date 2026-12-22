// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>A notification the build knows</b> (<c>NOTIFICATION-TYPE</c>, RFC 2578 §8): <c>IfMib.LinkDown</c>, its OID and the
/// objects its <c>OBJECTS</c> clause carries, shaped as <typeparamref name="TNotification"/>. A receiver's stream is
/// narrowed to it with <see cref="MibNotifications.OfType"/>, and one notification read as it with
/// <see cref="MibNotifications.As"/>; it is sent by handing its record to <c>sender.Trap(...)</c>.
/// </summary>
/// <typeparam name="TNotification">The generated record.</typeparam>
/// <param name="Name">The notification's descriptor.</param>
/// <param name="Oid">Its identity: the value of <c>snmpTrapOID.0</c>.</param>
/// <param name="Module">The module that defines it.</param>
public sealed record MibNotification<TNotification>(string Name, Oid Oid, string Module)
    : MibObject(Name, Oid, Module, null)
    where TNotification : IMibNotification<TNotification>
{
    /// <summary>The objects it carries, in the clause's order, which is the order they are sent in.</summary>
    public IReadOnlyList<MibNotificationObject> Objects { get; init; } = [];

    /// <summary>The INDEX its columns share, when they share one: what names the row it is about.</summary>
    public IReadOnlyList<MibIndexPart> Index { get; init; } = [];

    /// <summary>Whether that INDEX's last part is <c>IMPLIED</c>.</summary>
    public bool Implied { get; init; }
}

/// <summary>One object of a notification's <c>OBJECTS</c> clause (RFC 2578 §8.1).</summary>
/// <param name="Name">Its descriptor.</param>
/// <param name="Oid">Where it is registered.</param>
/// <param name="Syntax">Its base syntax.</param>
/// <param name="IsColumn">Whether it is a column, sent with the row's INDEX, or a scalar, sent with <c>.0</c>.</param>
public sealed record MibNotificationObject(string Name, Oid Oid, SmiType? Syntax, bool IsColumn);

/// <summary>A generated notification: bound from one that arrived, and written back as the varbinds it is sent as.</summary>
/// <typeparam name="TNotification">The notification type itself.</typeparam>
public interface IMibNotification<TNotification> where TNotification : IMibNotification<TNotification>
{
    /// <summary>The notification, as the build knows it.</summary>
    static abstract MibNotification<TNotification> Definition { get; }

    /// <summary>Build one from what arrived.</summary>
    /// <param name="payload">The notification's varbinds, its preamble excluded.</param>
    static abstract TNotification Bind(IReadOnlyList<Varbind> payload);

    /// <summary>The objects it carries, as varbinds, in the clause's order.</summary>
    IEnumerable<Varbind> ToVarbinds();
}

/// <summary>A notification that arrived, read as the type its MIB gives it, with the notification itself beside it: who sent it, when, and any varbinds past its clause.</summary>
/// <typeparam name="TNotification">The generated record.</typeparam>
/// <param name="Value">The objects it carries, typed.</param>
/// <param name="Received">The notification as it arrived.</param>
public readonly record struct SnmpNotificationSample<TNotification>(TNotification Value, SnmpNotification Received)
    where TNotification : IMibNotification<TNotification>;

/// <summary>
/// <b>A notification, as a record of the objects it carries.</b> A generated notification is properties and the
/// definition it is the shape of; binding and sending are this base's, planned once per type from
/// <see cref="MibNotification{TNotification}"/>.
/// </summary>
/// <typeparam name="TSelf">The notification type itself.</typeparam>
[SuppressMessage("Design", "CA1000:Do not declare static members on generic types", Justification = "The statics implement IMibNotification<TSelf>'s static abstracts.")]
[SuppressMessage("Design", "CA1033:Interface methods should be callable by child types", Justification = "The generated shape declares the public Definition itself; the explicit one is how generic code reaches it.")]
public abstract record MibNotificationRecord<[DynamicallyAccessedMembers(MibPlan.Members)] TSelf> : IMibNotification<TSelf>
    where TSelf : MibNotificationRecord<TSelf>, new()
{
    private static readonly Lazy<KeyValuePair<string, PropertyInfo>[]> Printed = new(() => [.. MibPlan.Properties<TSelf>()]);

    private static readonly Lazy<PayloadPlan> Plan = new(() => new PayloadPlan(MibPlan.Definition<TSelf, MibNotification<TSelf>>()));

    /// <summary>
    /// The row its columns are of, as INDEX arcs. Received, it is what followed the first column's OID. To send, it is worked
    /// out from the properties when they hold every part of the INDEX, as <c>linkDown</c>'s <c>ifIndex</c> does; otherwise say
    /// it: <c>Index = AcmeFanEntry.Key(2, 5).Index</c>.
    /// </summary>
    public Oid Index { get; init; } = Oid.Create(ReadOnlySpan<uint>.Empty);

    /// <summary>The objects the sender sent with a value their type cannot hold, by descriptor, with what it sent; the property is <see langword="null"/>.</summary>
    public IReadOnlyDictionary<string, SnmpValue> Unreadable { get; private set; } = FrozenDictionary<string, SnmpValue>.Empty;

    static MibNotification<TSelf> IMibNotification<TSelf>.Definition => Plan.Value.Notification;

    /// <summary>Bind one from what arrived. An object the sender left out, or sent as another type (see <see cref="Unreadable"/>), is null.</summary>
    /// <param name="payload">The notification's varbinds, its preamble excluded.</param>
    public static TSelf Bind(IReadOnlyList<Varbind> payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        PayloadPlan plan = Plan.Value;
        Oid? row = null;
        var found = new List<(PropertyInfo Property, object? Value)>(plan.Cells.Length);
        Dictionary<string, SnmpValue>? unreadable = null;
        foreach ((PropertyInfo property, MibNotificationObject carried, Func<SnmpValue, object?> read) in plan.Cells)
        {
            // By name, not by position: an agent that adds or reorders varbinds still says what each one is.
            foreach (Varbind varbind in payload)
            {
                if (varbind.Oid.Length <= carried.Oid.Length || !varbind.Oid.StartsWith(carried.Oid)) continue;
                if (carried.IsColumn) row ??= varbind.Oid.Suffix(carried.Oid);
                if (varbind.Value.IsException) break;
                if (MibPlan.Readable(varbind.Value, read, out object? value)) found.Add((property, value));
                else (unreadable ??= new(StringComparer.Ordinal))[carried.Name] = varbind.Value;
                break;
            }
        }

        TSelf bound = row is { } index ? new TSelf { Index = index } : new TSelf();
        foreach ((PropertyInfo property, object? value) in found) property.SetValue(bound, value);
        if (unreadable is not null) ((MibNotificationRecord<TSelf>)bound).Unreadable = unreadable;
        return bound;
    }

    /// <inheritdoc/>
    /// <exception cref="InvalidOperationException">It carries columns, and neither <see cref="Index"/> nor its properties say of which row.</exception>
    public IEnumerable<Varbind> ToVarbinds()
    {
        PayloadPlan plan = Plan.Value;
        Oid index = Index.Length > 0 || !plan.Cells.Any(cell => cell.Object.IsColumn) ? Index : Row(plan);
        return
        [
            .. from cell in plan.Cells
               let value = MibValues.Write(cell.Property.GetValue(this), cell.Object.Syntax)
               where value is not null
               select new Varbind(cell.Object.IsColumn ? cell.Object.Oid.Concat(index) : cell.Object.Oid.Append(0), value.Value),
        ];
    }

    // The row, from the properties that are its INDEX.
    private Oid Row(PayloadPlan plan)
    {
        MibNotification<TSelf> notification = plan.Notification;
        var parts = new SnmpValue?[notification.Index.Count];
        for (int i = 0; i < parts.Length; i++)
        {
            PropertyInfo? property = plan.Cells.FirstOrDefault(cell => cell.Object.Name == notification.Index[i].Name).Property;
            parts[i] = property is null ? null : MibValues.Write(property.GetValue(this), notification.Index[i].Syntax);
        }

        return parts.Length > 0 && parts.All(part => part is not null)
            ? MibValues.JoinIndex(parts, notification.Implied, [.. notification.Index.Select(part => part.FixedLength)])
            : throw new InvalidOperationException($"{notification.Name} carries columns, and nothing says of which row: set Index, for instance from the row's Key(...).Index");
    }

    /// <summary>The members a generated notification's <c>ToString</c> prints, each as its descriptor and value.</summary>
    /// <param name="builder">What <c>ToString</c> is building.</param>
    /// <returns>Whether anything was printed.</returns>
    protected bool PrintCells(StringBuilder builder) => MibPlan.Print(builder, this, Printed.Value, Index);

    private sealed class PayloadPlan
    {
        public PayloadPlan(MibNotification<TSelf> notification)
        {
            Notification = notification;
            Dictionary<string, PropertyInfo> properties = MibPlan.Properties<TSelf>();
            Cells = [.. notification.Objects.Where(o => properties.ContainsKey(o.Name)).Select(o => (properties[o.Name], o, MibPlan.Reader(properties[o.Name].PropertyType)))];
        }

        public MibNotification<TSelf> Notification { get; }

        public (PropertyInfo Property, MibNotificationObject Object, Func<SnmpValue, object?> Read)[] Cells { get; }
    }
}

/// <summary>Reading what arrives as the type its MIB gives it.</summary>
public static class MibNotifications
{
    /// <summary>
    /// This notification as <paramref name="definition"/>'s record, or <see langword="null"/> when it is another:
    /// <c>if (notification.As(IfMib.LinkDown) is { } down) ...</c>. A version 1 trap is one too, by the identity RFC 3584 §3.1 gives it.
    /// </summary>
    /// <typeparam name="TNotification">The generated record.</typeparam>
    /// <param name="notification">What arrived.</param>
    /// <param name="definition">The notification to read it as.</param>
    public static TNotification? As<TNotification>(this SnmpNotification notification, MibNotification<TNotification> definition)
        where TNotification : class, IMibNotification<TNotification>
    {
        ArgumentNullException.ThrowIfNull(notification);
        ArgumentNullException.ThrowIfNull(definition);
        return notification.TrapOid.Equals(definition.Oid) ? TNotification.Bind(notification.Varbinds) : null;
    }

    /// <summary>
    /// Only the notifications that are <paramref name="definition"/>, typed:
    /// <c>await foreach (var down in receiver.OfType(IfMib.LinkDown))</c>.
    /// </summary>
    /// <typeparam name="TNotification">The generated record.</typeparam>
    /// <param name="notifications">What arrives: a receiver, or any stream of notifications.</param>
    /// <param name="definition">The notification to keep.</param>
    /// <param name="cancellationToken">Stops the enumeration.</param>
    public static IAsyncEnumerable<SnmpNotificationSample<TNotification>> OfType<TNotification>(
        this IAsyncEnumerable<SnmpNotification> notifications, MibNotification<TNotification> definition, CancellationToken cancellationToken = default)
        where TNotification : class, IMibNotification<TNotification>
    {
        ArgumentNullException.ThrowIfNull(notifications);
        ArgumentNullException.ThrowIfNull(definition);
        return Kept(notifications, definition, cancellationToken);

        static async IAsyncEnumerable<SnmpNotificationSample<TNotification>> Kept(
            IAsyncEnumerable<SnmpNotification> notifications, MibNotification<TNotification> definition, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await foreach (SnmpNotification notification in notifications.WithCancellation(cancellationToken).ConfigureAwait(false))
                if (notification.As(definition) is { } typed) yield return new(typed, notification);
        }
    }
}
