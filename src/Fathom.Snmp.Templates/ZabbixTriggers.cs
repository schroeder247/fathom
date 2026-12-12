// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using System.Linq.Expressions;

namespace Fathom;

/// <summary>
/// <b>A rule of the plane, written as a Zabbix trigger.</b> The rule's predicate is the expression tree the
/// plane compiles (<see cref="FathomPredicates.Parse"/>); this reads that same tree and writes the subset of it a
/// trigger can say: <c>Object.Name == "x" &amp;&amp; Value.ToInt64() == 2</c> is <c>last(/T/x)=2</c>,
/// <c>Value.ToString(null).Contains("down")</c> is <c>find(/T/x,,"like","down")=1</c>, and <c>&amp;&amp;</c>,
/// <c>||</c>, <c>!</c> are <c>and</c>, <c>or</c>, <c>not</c>. What a trigger cannot say is refused by name,
/// the way a lambda is refused in a configuration, rather than exported as something that looks right.
/// </summary>
public static class ZabbixTriggers
{
    /// <summary>Write a rule's predicate as a trigger expression.</summary>
    /// <param name="when">The predicate, as the plane parsed it.</param>
    /// <param name="template">The template's name, which every item reference carries.</param>
    /// <param name="items">What an object's item is called; <see langword="null"/> for an object the template has no item for.</param>
    /// <exception cref="InvalidOperationException">The predicate says something a trigger cannot.</exception>
    public static ZabbixTrigger Translate(Expression<Func<SnmpVariableSample, bool>> when, string template, Func<string, ZabbixTriggerItem?> items)
        => TryTranslate(when, template, items, requireItems: true)!;

    /// <summary>
    /// The same, answering <see langword="null"/> when the predicate names an object the template has no item
    /// for — a policy armed at a device whose watches never collect the object it is about, which the plane
    /// would never fire either.
    /// </summary>
    /// <param name="when">The predicate, as the plane parsed it.</param>
    /// <param name="template">The template's name.</param>
    /// <param name="items">What an object's item is called; <see langword="null"/> for an object the template has no item for.</param>
    /// <param name="requireItems">Whether an object without an item is refused rather than answered with <see langword="null"/>.</param>
    public static ZabbixTrigger? TryTranslate(Expression<Func<SnmpVariableSample, bool>> when, string template, Func<string, ZabbixTriggerItem?> items, bool requireItems)
    {
        ArgumentNullException.ThrowIfNull(when);
        ArgumentException.ThrowIfNullOrWhiteSpace(template);
        ArgumentNullException.ThrowIfNull(items);
        var writer = new Writer(template, items);
        string expression;
        try { expression = writer.Boolean(when.Body, selector: null); }
        catch (UncollectedException) when (!requireItems) { return null; }
        if (writer.Used.Count == 0) throw new InvalidOperationException("the rule names no object: a trigger needs an item, so the predicate must say which object it is about (Object.Name == \"...\")");
        string? table = writer.Used.Select(item => item.Table).FirstOrDefault(t => t is not null);
        return new ZabbixTrigger(expression, writer.Used.Any(item => item.Prototype), table);
    }

    /// <summary>The predicate names an object the template has no item for.</summary>
    private sealed class UncollectedException : InvalidOperationException
    {
        public UncollectedException() { }
        public UncollectedException(string message) : base(message) { }
        public UncollectedException(string message, Exception innerException) : base(message, innerException) { }
    }

    private sealed class Writer(string template, Func<string, ZabbixTriggerItem?> items)
    {
        public List<ZabbixTriggerItem> Used { get; } = [];

        // A boolean subtree. The selector is the object name an enclosing && established (Object.Name == "x"),
        // which the value comparisons beside it are about.
        public string Boolean(Expression node, string? selector)
        {
            switch (node)
            {
                case BinaryExpression { NodeType: ExpressionType.AndAlso } and_:
                    {
                        // One side may only say which object; then the other side is about that object.
                        string? named = Selector(and_.Left) ?? Selector(and_.Right) ?? selector;
                        string? left = Selector(and_.Left) is not null ? null : Boolean(and_.Left, named);
                        string? right = Selector(and_.Right) is not null ? null : Boolean(and_.Right, named);
                        if (left is null && right is null) throw new InvalidOperationException("the rule only names an object; a trigger needs a condition on its value");
                        return left is null ? right! : right is null ? left : $"({left}) and ({right})";
                    }

                case BinaryExpression { NodeType: ExpressionType.OrElse } or_:
                    return $"({Boolean(or_.Left, selector)}) or ({Boolean(or_.Right, selector)})";

                case UnaryExpression { NodeType: ExpressionType.Not } not_:
                    return $"not ({Boolean(not_.Operand, selector)})";

                case BinaryExpression { NodeType: ExpressionType.Equal or ExpressionType.NotEqual or ExpressionType.LessThan or ExpressionType.LessThanOrEqual or ExpressionType.GreaterThan or ExpressionType.GreaterThanOrEqual } compare:
                    {
                        if (Selector(compare) is not null) throw new InvalidOperationException("the rule only names an object; a trigger needs a condition on its value");
                        Comparison written = Operands(compare, selector);
                        return $"{written.Item}{Operator(written.Op)}{written.Literal}";
                    }

                case MethodCallExpression { Method.Name: "Contains" } contains when IsValueText(contains.Object) && contains.Arguments.Count == 1:
                    return $"find({Reference(selector, function: "find")},,\"like\",{Literal(contains.Arguments[0])})=1";

                // One argument, or an explicit Ordinal: a Zabbix `regexp` is case-sensitive and byte-oriented,
                // so Ordinal is the one comparison it means. Anything else -- OrdinalIgnoreCase, a culture --
                // would export as a case-sensitive match and quietly not fire, so it is refused by falling
                // through to the default arm. `Contains` already refuses the same way; this now matches it.
                case MethodCallExpression { Method.Name: "StartsWith" or "EndsWith" } affix
                    when IsValueText(affix.Object) && Ordinal(affix.Arguments):
                    return $"find({Reference(selector, function: "find")},,\"regexp\",\"{(affix.Method.Name == "StartsWith" ? "^" : "")}{Regex(affix.Arguments[0])}{(affix.Method.Name == "EndsWith" ? "$" : "")}\")=1";

                case ConstantExpression { Value: bool truth }:
                    return truth ? "1=1" : "1=0";

                default:
                    throw new InvalidOperationException($"a trigger cannot say '{node}': it compares the value (Value.ToInt64() > 90, Value.ToString().Contains(\"x\")), names the object (Object.Name == \"x\", or Object.Name.StartsWith(\"x.\") for every row), and joins with &&, ||, !");
            }
        }

        // `Object.Name == "x"`, or `Object.Name.StartsWith("x.")` for every instance of x: the one comparison that is not
        // about the value. Returns the name, or null. The prefix is the form that matches in Fathom's own plane, where a
        // sample's name carries its instance (`ifOperStatus.2`), so a rule written to fire there exports as the same
        // trigger the bare name does.
        private static string? Selector(Expression node)
        {
            if (node is MethodCallExpression { Method.Name: "StartsWith", Object: { } named } prefix && IsObjectName(named) && Ordinal(prefix.Arguments)
                && prefix.Arguments[0] is ConstantExpression { Value: string column } && column.Length > 1 && column[^1] == '.')
                return column[..^1];
            if (node is not BinaryExpression { NodeType: ExpressionType.Equal } equal) return null;
            if (IsObjectName(equal.Left) && equal.Right is ConstantExpression { Value: string name }) return name;
            if (IsObjectName(equal.Right) && equal.Left is ConstantExpression { Value: string other }) return other;
            return null;
        }

        private static bool IsObjectName(Expression node)
            => node is MemberExpression { Member.Name: "Name", Expression: MemberExpression { Member.Name: "Object", Expression: ParameterExpression } };

        // `Value`, `Value.ToInt64()`, `Value.As<int>()`, `Value.ToString()`, `(long)Value`: the sample's value, however it is read.
        private static bool IsValue(Expression? node) => node switch
        {
            MemberExpression { Member.Name: "Value", Expression: ParameterExpression } => true,
            MethodCallExpression { Method.Name: "ToInt64" or "AsInt64" or "As" or "ToString" or "ToDouble" } call => IsValue(call.Object),
            UnaryExpression { NodeType: ExpressionType.Convert } convert => IsValue(convert.Operand),
            _ => false,
        };

        private static bool IsValueText(Expression? node) => node is MethodCallExpression { Method.Name: "ToString" } call && IsValue(call.Object);

        /// <summary>Whether an affix call's arguments are one the Zabbix grammar can say: the literal, optionally with <see cref="StringComparison.Ordinal"/>.</summary>
        /// <param name="arguments">The call's arguments.</param>
        private static bool Ordinal(System.Collections.ObjectModel.ReadOnlyCollection<Expression> arguments) => arguments.Count switch
        {
            1 => true,
            2 => arguments[1] is ConstantExpression { Value: StringComparison.Ordinal },
            _ => false,
        };

        /// <summary>
        /// A comparison as Zabbix must read it: the item on the left, the literal on the right, and the
        /// operator that means the same thing in that order.
        /// </summary>
        /// <remarks>
        /// Zabbix's grammar has no <c>100 &lt; last(/T/x)</c> form, so a rule written that way has to be turned
        /// around — and turning a comparison around inverts its operator. The flip happens in
        /// <see cref="Reversed"/>, at construction, so the emitter has no access to the original node's
        /// operator and cannot use it: <b>the inversion is unstateable rather than merely fixed</b>. It was
        /// stateable before, and stated, and a reversed threshold exported as its own opposite.
        /// </remarks>
        /// <param name="Item">The Zabbix item reference.</param>
        /// <param name="Op">The operator, as written left-to-right.</param>
        /// <param name="Literal">The constant side.</param>
        private sealed record Comparison(string Item, ExpressionType Op, string Literal)
        {
            /// <summary>The same comparison read from the other side, with the operator turned to match.</summary>
            /// <param name="item">The item reference.</param>
            /// <param name="written">The operator as the C# expression wrote it, literal-first.</param>
            /// <param name="literal">The constant side.</param>
            public static Comparison Reversed(string item, ExpressionType written, string literal) =>
                new(item, written switch
                {
                    ExpressionType.LessThan => ExpressionType.GreaterThan,
                    ExpressionType.LessThanOrEqual => ExpressionType.GreaterThanOrEqual,
                    ExpressionType.GreaterThan => ExpressionType.LessThan,
                    ExpressionType.GreaterThanOrEqual => ExpressionType.LessThanOrEqual,
                    _ => written,                    // == and != read the same from either side
                }, literal);
        }

        private Comparison Operands(BinaryExpression compare, string? selector)
        {
            if (IsValue(compare.Left) && IsLiteral(compare.Right))
                return new Comparison(Reference(selector, function: "last"), compare.NodeType, Literal(compare.Right));
            if (IsValue(compare.Right) && IsLiteral(compare.Left))
                return Comparison.Reversed(Reference(selector, function: "last"), compare.NodeType, Literal(compare.Left));
            throw new InvalidOperationException($"a trigger compares the sample's value to a constant; '{compare}' does not");
        }

        private static bool IsLiteral(Expression node) => node is ConstantExpression || node is UnaryExpression { NodeType: ExpressionType.Convert, Operand: ConstantExpression };

        private static object? Value(Expression node) => node switch
        {
            ConstantExpression constant => constant.Value,
            UnaryExpression { Operand: ConstantExpression inner } => inner.Value,
            _ => throw new InvalidOperationException($"'{node}' is not a constant"),
        };

        /// <summary>The constant as the rule's author wrote it, before any of Zabbix's quoting.</summary>
        private static string Text(Expression node) => Value(node) switch
        {
            null => string.Empty,
            string text => text,
            bool truth => truth ? "1" : "0",
            IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
            var other => other.ToString() ?? string.Empty,
        };

        // What a quoted Zabbix string may not carry raw: its own delimiter, and the backslash that escapes it.
        private static string Quoted(string text)
            => "\"" + text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

        private static string Literal(Expression node) => Value(node) switch
        {
            null => "\"\"",
            string text => Quoted(text),
            bool truth => truth ? "1" : "0",
            IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
            var other => other.ToString() ?? "\"\"",
        };

        // Zabbix's `regexp` operator takes a real regular expression, so every metacharacter in a literal has
        // to be escaped -- not just the dot. `StartsWith("a+b")` was becoming `^a+b`, which matches `aaab`.
        // System.Text.RegularExpressions.Regex.Escape is the BCL's answer and covers the set exactly.
        //
        // ORDER IS THE WHOLE DEFECT HERE. This used to be Regex.Escape(Literal(node).Trim('"')) -- the literal
        // was quoted and backslash-escaped first, and the Trim then ate the delimiters AND the escaped quote's
        // own character with them, so StartsWith("ab\"") exported as the pattern ^ab\ : a rule about a quote
        // became a rule about a backslash, silently. The two escapings are for two different readers and have
        // to happen in the reader's order -- the regex engine's first, over the text the author actually
        // wrote, then Zabbix's over the pattern that produces, because the pattern is delivered inside a
        // quoted string and Regex.Escape does not escape a quote.
        // Only the quote is escaped on the way out, never the backslash: inside a quoted Zabbix parameter a
        // backslash escapes `"` and nothing else -- `\\` is not collapsed -- so doubling one would reach the
        // regex engine as a literal backslash and change what the pattern means.
        private static string Regex(Expression node)
            => System.Text.RegularExpressions.Regex.Escape(Text(node)).Replace("\"", "\\\"", StringComparison.Ordinal);

        private string Reference(string? selector, string function = "last")
        {
            if (selector is null) throw new InvalidOperationException("the rule compares a value but names no object (Object.Name == \"...\"); a trigger needs an item");
            ZabbixTriggerItem item = items(selector) ?? throw new UncollectedException($"the rule names '{selector}', which the template has no item for: the watch does not collect it");
            if (!Used.Contains(item)) Used.Add(item);
            return function == "last" ? $"last(/{template}/{item.Key})" : $"/{template}/{item.Key}";
        }

        private static string Operator(ExpressionType type) => type switch
        {
            ExpressionType.Equal => "=",
            ExpressionType.NotEqual => "<>",
            ExpressionType.LessThan => "<",
            ExpressionType.LessThanOrEqual => "<=",
            ExpressionType.GreaterThan => ">",
            ExpressionType.GreaterThanOrEqual => ">=",
            _ => throw new InvalidOperationException($"{type} is not a comparison"),
        };
    }
}

/// <summary>What an object's item is called in a template: its key, and whether it is a prototype under a discovery rule.</summary>
/// <param name="Key">The item key — <c>sysDescr</c>, or <c>ifOperStatus[{#SNMPINDEX}]</c> for a column.</param>
/// <param name="Prototype">Whether the item is a prototype, so a trigger over it is one too.</param>
/// <param name="Table">The table whose discovery rule the prototype belongs to; <see langword="null"/> for a scalar.</param>
public sealed record ZabbixTriggerItem(string Key, bool Prototype, string? Table);

/// <summary>A rule as a trigger: its expression, and whether it is a prototype (over a table's rows).</summary>
/// <param name="Expression">The Zabbix expression.</param>
/// <param name="Prototype">Whether it belongs under a discovery rule.</param>
/// <param name="Table">The table whose rule it belongs under, when a prototype.</param>
public sealed record ZabbixTrigger(string Expression, bool Prototype, string? Table);
