// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections;
using System.Globalization;
using System.Management.Automation;
using System.Management.Automation.Language;

namespace Fathom.PowerShell;

/// <summary>
/// <b>A scriptblock predicate, written as the grammar the configuration stores.</b> In the shell a predicate is a
/// scriptblock — <c>{ $_.Value -gt 90 -and $_.Target.Tags.role -eq 'core' }</c> — and in a file it is the text the SDK
/// already compiles (<see cref="FathomPredicates"/>): <c>Value &gt; 90 &amp;&amp; Tag("role") == "core"</c>. This walks the
/// scriptblock's own syntax tree (<see cref="System.Management.Automation.Language"/>, which the shell parsed already)
/// and writes that text, the way the ActiveDirectory module turns <c>-Filter { … }</c> into LDAP: so what is stored can
/// be printed back into the file and read by every other reader of the grammar, which a compiled delegate could not.
/// </summary>
/// <remarks>
/// The subset is what the grammar can say: members of <c>$_</c> (and their methods), the comparison operators, <c>-like</c>
/// with a prefix, suffix or infix pattern, <c>-in</c> and <c>-contains</c>, <c>-and</c> <c>-or</c> <c>-not</c>, literals, and
/// variables of the caller, read once, when the cmdlet runs. Anything else — a command, a loop, <c>-match</c> — is refused
/// naming the part and where it is, rather than translated into something that means less.
/// <para>
/// Text compares as the shell compares it (beta PS-001): <c>-eq</c>, <c>-like</c>, <c>-in</c> and their <c>-i</c> forms ignore
/// case, so <c>{ $_.Target -eq 'CORE-2' }</c> keeps what <c>Where-Object</c> keeps; the <c>-c</c> forms are ordinal. Which
/// members are text is read off the type the predicate is over, so a number is still compared as a number.
/// </para>
/// </remarks>
internal static class FathomPredicateText
{
    /// <summary>The grammar text the scriptblock says.</summary>
    /// <param name="block">The predicate.</param>
    /// <param name="state">Where the caller's variables are read.</param>
    /// <param name="subject">What <c>$_</c> is: a sample, unless said otherwise (a policy's <c>When</c> is over a device).</param>
    public static string Of(ScriptBlock block, SessionState? state, Type? subject = null)
    {
        ArgumentNullException.ThrowIfNull(block);
        var ast = (ScriptBlockAst)block.Ast;
        if (ast.ParamBlock is not null || ast.BeginBlock is not null || ast.ProcessBlock is not null || ast.DynamicParamBlock is not null
            || ast.EndBlock is not { Statements.Count: 1 } end || end.Statements[0] is not PipelineAst pipeline)
            throw Refused(ast, "a predicate is one expression over $_");
        return new Writer(state, subject ?? typeof(SnmpVariableSample)).Pipeline(pipeline);
    }

    private static ArgumentTransformationMetadataException Refused(Ast at, string why)
        => new($"{why}: '{at.Extent.Text}' (line {at.Extent.StartLineNumber.ToString(CultureInfo.InvariantCulture)}, column {at.Extent.StartColumnNumber.ToString(CultureInfo.InvariantCulture)}) has no counterpart in the predicate grammar");

    private sealed class Writer(SessionState? state, Type subject)
    {
        private const string IgnoreCase = "StringComparison.OrdinalIgnoreCase";
        private const string Ordinal = "StringComparison.Ordinal";

        public string Pipeline(PipelineBaseAst pipeline)
            => pipeline is PipelineAst { PipelineElements: [CommandExpressionAst { Redirections.Count: 0 } command] }
                ? Expression(command.Expression)
                : throw Refused(pipeline, "a command cannot run inside a predicate");

        private string Expression(ExpressionAst expression) => expression switch
        {
            BinaryExpressionAst binary => Binary(binary),
            UnaryExpressionAst { TokenKind: TokenKind.Not or TokenKind.Exclaim } not => $"!({Expression(not.Child)})",
            ParenExpressionAst paren => $"({Pipeline(paren.Pipeline)})",
            StringConstantExpressionAst text => Literal(text.Value),
            ConstantExpressionAst constant => Literal(constant.Value),
            VariableExpressionAst variable when IsItem(variable) => throw Refused(variable, "a predicate reads a member of $_ ($_.Value, $_.Object.Name)"),
            VariableExpressionAst variable => Literal(Read(variable)),
            InvokeMemberExpressionAst call => Call(call),
            MemberExpressionAst member => Path(member),
            _ => throw Refused(expression, "not a part a predicate can say"),
        };

        private string Binary(BinaryExpressionAst binary)
        {
            switch (binary.Operator)
            {
                case TokenKind.And: return $"{Operand(binary.Left)} && {Operand(binary.Right)}";
                case TokenKind.Or: return $"{Operand(binary.Left)} || {Operand(binary.Right)}";
                case TokenKind.Ilike or TokenKind.Clike: return Like(binary, negate: false);
                case TokenKind.Inotlike or TokenKind.Cnotlike: return Like(binary, negate: true);
                case TokenKind.Iin or TokenKind.Cin: return AnyOf(binary.Left, Values(binary.Right), negate: false, Cased(binary.Operator));
                case TokenKind.Inotin or TokenKind.Cnotin: return AnyOf(binary.Left, Values(binary.Right), negate: true, Cased(binary.Operator));
                case TokenKind.Icontains or TokenKind.Ccontains: return Contains(binary, negate: false);
                case TokenKind.Inotcontains or TokenKind.Cnotcontains: return Contains(binary, negate: true);
            }

            string op = binary.Operator switch
            {
                TokenKind.Ieq or TokenKind.Ceq => "==",
                TokenKind.Ine or TokenKind.Cne => "!=",
                TokenKind.Igt or TokenKind.Cgt => ">",
                TokenKind.Ige or TokenKind.Cge => ">=",
                TokenKind.Ilt or TokenKind.Clt => "<",
                TokenKind.Ile or TokenKind.Cle => "<=",
                _ => throw Refused(binary, $"the operator {binary.ErrorPosition.Text} is not one a predicate has (use -eq -ne -gt -ge -lt -le -like -in -contains -and -or -not)"),
            };
            string left = Expression(binary.Left);
            string right = Expression(binary.Right);
            // A value compared with a word is its label: { $_.Value -eq 'down' } is the sample's Text, which renders
            // an enumeration by its label, since an SNMP value is a number and 'down' is what the MIB calls it.
            bool label = op is "==" or "!=" && left == "Value" && Constant(binary.Right) is string word && !double.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out _);
            if (label) left = "Text";
            // Text against text, as the shell compares it: -eq and -ieq ignore case, -ceq does not.
            if (op is "==" or "!=" && !Cased(binary.Operator) && Constant(binary.Right) is string && (label || IsText(binary.Left)))
                return $"{(op == "!=" ? "!" : string.Empty)}string.Equals({left}, {right}, {IgnoreCase})";
            return $"{left} {op} {right}";
        }

        // A logical operand keeps its own grouping, whatever precedence the grammar would give it.
        private string Operand(ExpressionAst side)
            => side is BinaryExpressionAst { Operator: TokenKind.And or TokenKind.Or } ? $"({Expression(side)})" : Expression(side);

        private string Like(BinaryExpressionAst binary, bool negate)
        {
            if (Constant(binary.Right) is not string pattern) throw Refused(binary.Right, "-like takes a pattern written as text");
            string left = Expression(binary.Left);
            string core = pattern.Trim('*');
            if (core.Length == 0 || core.IndexOfAny(['*', '?', '[', ']', '`']) >= 0)
                throw Refused(binary.Right, "-like here takes a word, a word*, a *word or a *word*");
            // -like ignores case and -clike does not; either way the comparison is said, never left to the culture.
            string comparison = Cased(binary.Operator) ? Ordinal : IgnoreCase;
            string said = (pattern.StartsWith('*'), pattern.EndsWith('*')) switch
            {
                (false, false) => $"string.Equals({left}, {Literal(core)}, {comparison})",
                (false, true) => $"{left}.StartsWith({Literal(core)}, {comparison})",
                (true, false) => $"{left}.EndsWith({Literal(core)}, {comparison})",
                (true, true) => $"{left}.Contains({Literal(core)}, {comparison})",
            };
            return negate ? $"!({said})" : said;
        }

        private string Contains(BinaryExpressionAst binary, bool negate)
        {
            // A list on the left is -in turned round; a member on the left is a collection the sample holds.
            if (Constant(binary.Left) is IEnumerable and not string || binary.Left is ArrayLiteralAst or ArrayExpressionAst)
                return AnyOf(binary.Right, Values(binary.Left), negate, Cased(binary.Operator));
            string said = $"{Expression(binary.Left)}.Contains({Expression(binary.Right)})";
            return negate ? $"!({said})" : said;
        }

        private string AnyOf(ExpressionAst item, List<object?> values, bool negate, bool cased)
        {
            if (values.Count == 0) return negate ? "true" : "false";
            string left = Expression(item);
            bool text = !cased && IsText(item);
            string said = string.Join(" || ", values.Select(value => text && value is string
                ? $"string.Equals({left}, {Literal(value)}, {IgnoreCase})"
                : $"{left} == {Literal(value)}"));
            return negate ? $"!({said})" : values.Count == 1 ? said : $"({said})";
        }

        private List<object?> Values(ExpressionAst list) => list switch
        {
            ArrayLiteralAst literal => [.. literal.Elements.Select(Constant)],
            ArrayExpressionAst { SubExpression.Statements: [PipelineAst { PipelineElements: [CommandExpressionAst inner] }] } => Values(inner.Expression),
            ParenExpressionAst { Pipeline: PipelineAst { PipelineElements: [CommandExpressionAst inner] } } => Values(inner.Expression),
            _ => Constant(list) switch
            {
                string one => [one],
                IEnumerable many => [.. many.Cast<object?>().Select(Plain)],
                var one => [one],
            },
        };

        // What a literal or a caller's variable holds, read now.
        private object? Constant(ExpressionAst expression) => expression switch
        {
            StringConstantExpressionAst text => text.Value,
            ConstantExpressionAst constant => constant.Value,
            VariableExpressionAst variable when !IsItem(variable) => Read(variable),
            _ => null,
        };

        private object? Read(VariableExpressionAst variable)
        {
            string name = variable.VariablePath.UserPath;
            if (string.Equals(name, "true", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(name, "false", StringComparison.OrdinalIgnoreCase)) return false;
            if (string.Equals(name, "null", StringComparison.OrdinalIgnoreCase)) return null;
            if (state is null) throw Refused(variable, "a variable is read where the predicate was written");
            return Plain(state.PSVariable.GetValue(name) ?? throw Refused(variable, $"${name} holds nothing"));
        }

        private static object? Plain(object? value) => value is PSObject wrapped ? wrapped.BaseObject : value;

        private static bool Cased(TokenKind op) => op is TokenKind.Ceq or TokenKind.Cne or TokenKind.Clike or TokenKind.Cnotlike
            or TokenKind.Cin or TokenKind.Cnotin or TokenKind.Ccontains or TokenKind.Cnotcontains;

        // Whether a side reads text off $_: a tag, or a member or method whose type, walked from the subject, is a string.
        // Anything not known to be text is compared as written, so a number or an enumeration keeps its own equality.
        private bool IsText(ExpressionAst side)
        {
            switch (side)
            {
                case InvokeMemberExpressionAst { Member: StringConstantExpressionAst method } call:
                    Type? owner = call.Expression is VariableExpressionAst variable && IsItem(variable) ? subject
                        : call.Expression is MemberExpressionAst receiver ? Walk(subject, SafeMembers(receiver)) : null;
                    return owner?.GetMethods().FirstOrDefault(found => string.Equals(found.Name, method.Value, StringComparison.OrdinalIgnoreCase))?.ReturnType == typeof(string);
                case MemberExpressionAst member:
                    List<string> names;
                    try { names = Members(member, member); }
                    catch (ArgumentTransformationMetadataException) { return false; }
                    int tags = names.FindIndex(name => string.Equals(name, "Tags", StringComparison.OrdinalIgnoreCase));
                    if (tags >= 0) return tags + 2 == names.Count;
                    return Walk(subject, names) == typeof(string);
                default:
                    return false;
            }
        }

        private static List<string> SafeMembers(MemberExpressionAst member)
        {
            try { return Members(member, member); }
            catch (ArgumentTransformationMetadataException) { return []; }
        }

        private static Type? Walk(Type? type, List<string> names)
        {
            foreach (string name in names)
                type = type?.GetProperty(name, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.IgnoreCase)?.PropertyType;
            return type;
        }

        private static bool IsItem(VariableExpressionAst variable)
            => variable.VariablePath.UserPath == "_" || string.Equals(variable.VariablePath.UserPath, "PSItem", StringComparison.OrdinalIgnoreCase);

        // $_.Object.Name, $_.Target.Tags.role -> Object.Name, Tag("role"): the grammar's word for a tag is Tag(name).
        private static string Path(MemberExpressionAst member)
        {
            List<string> names = Members(member, member);
            int tags = names.FindIndex(name => string.Equals(name, "Tags", StringComparison.OrdinalIgnoreCase));
            if (tags >= 0 && tags + 1 < names.Count)
            {
                List<string> before = names[..tags];
                if (before is [.., var last] && string.Equals(last, "Target", StringComparison.OrdinalIgnoreCase)) before.RemoveAt(before.Count - 1);
                string tag = $"Tag({Literal(names[tags + 1])})";
                return string.Join('.', [.. before, tag, .. names[(tags + 2)..]]);
            }

            return string.Join('.', names);
        }

        private string Call(InvokeMemberExpressionAst call)
        {
            if (call.Member is not StringConstantExpressionAst method || call.Static) throw Refused(call, "a predicate calls a method of $_ or of its members");
            string arguments = string.Join(", ", (call.Arguments ?? []).Select(Expression));
            return call.Expression is VariableExpressionAst variable && IsItem(variable)
                ? $"{method.Value}({arguments})"
                : $"{Path(call.Expression as MemberExpressionAst ?? throw Refused(call, "a predicate calls a method of $_ or of its members"))}.{method.Value}({arguments})";
        }

        private static List<string> Members(ExpressionAst expression, Ast whole) => expression switch
        {
            VariableExpressionAst variable when IsItem(variable) => [],
            InvokeMemberExpressionAst => throw Refused(whole, "a predicate reads members of $_"),
            MemberExpressionAst { Static: false, Member: StringConstantExpressionAst name } member => [.. Members(member.Expression, whole), name.Value],
            _ => throw Refused(whole, "a predicate reads members of $_"),
        };

        private static string Literal(object? value) => value switch
        {
            null => "null",
            bool flag => flag ? "true" : "false",
            string text => "\"" + text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"",
            Enum named => Literal(named.ToString()),
            IFormattable number when value is byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal
                => number.ToString(null, CultureInfo.InvariantCulture),
            _ => throw new ArgumentTransformationMetadataException($"a {value.GetType().Name} has no literal in the predicate grammar; give text, a number or $true/$false"),
        };
    }
}

/// <summary>
/// <b>A predicate parameter takes a scriptblock or the grammar's text.</b> A scriptblock is written as the text the
/// configuration stores (<see cref="FathomPredicateText"/>); text is the grammar already, for whoever writes it directly,
/// as the ActiveDirectory module keeps <c>-LdapFilter</c> beside <c>-Filter</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
public sealed class PredicateTransformationAttribute : ArgumentTransformationAttribute
{
    /// <summary>A predicate over a sample.</summary>
    public PredicateTransformationAttribute() : this(typeof(SnmpVariableSample)) { }

    /// <summary>A predicate over <paramref name="subject"/>: what <c>$_</c> is, which says which of its members are text.</summary>
    /// <param name="subject">The type the predicate is over.</param>
    public PredicateTransformationAttribute(Type subject) => Subject = subject;

    /// <summary>The type the predicate is over.</summary>
    public Type Subject { get; }

    /// <inheritdoc/>
    public override object Transform(EngineIntrinsics engineIntrinsics, object inputData)
        => (inputData is PSObject wrapped ? wrapped.BaseObject : inputData) is ScriptBlock block
            ? FathomPredicateText.Of(block, engineIntrinsics?.SessionState, Subject)
            : inputData;
}
