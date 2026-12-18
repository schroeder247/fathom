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
/// </remarks>
internal static class FathomPredicateText
{
    /// <summary>The grammar text the scriptblock says.</summary>
    /// <param name="block">The predicate.</param>
    /// <param name="state">Where the caller's variables are read.</param>
    public static string Of(ScriptBlock block, SessionState? state)
    {
        ArgumentNullException.ThrowIfNull(block);
        var ast = (ScriptBlockAst)block.Ast;
        if (ast.ParamBlock is not null || ast.BeginBlock is not null || ast.ProcessBlock is not null || ast.DynamicParamBlock is not null
            || ast.EndBlock is not { Statements.Count: 1 } end || end.Statements[0] is not PipelineAst pipeline)
            throw Refused(ast, "a predicate is one expression over $_");
        return new Writer(state).Pipeline(pipeline);
    }

    private static ArgumentTransformationMetadataException Refused(Ast at, string why)
        => new($"{why}: '{at.Extent.Text}' (line {at.Extent.StartLineNumber.ToString(CultureInfo.InvariantCulture)}, column {at.Extent.StartColumnNumber.ToString(CultureInfo.InvariantCulture)}) has no counterpart in the predicate grammar");

    private sealed class Writer(SessionState? state)
    {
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
                case TokenKind.Iin or TokenKind.Cin: return AnyOf(binary.Left, Values(binary.Right), negate: false);
                case TokenKind.Inotin or TokenKind.Cnotin: return AnyOf(binary.Left, Values(binary.Right), negate: true);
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
            if (op is "==" or "!=" && left == "Value" && Constant(binary.Right) is string word && !double.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
                left = "Text";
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
            string said = (pattern.StartsWith('*'), pattern.EndsWith('*')) switch
            {
                (false, false) => $"{left} == {Literal(core)}",
                (false, true) => $"{left}.StartsWith({Literal(core)})",
                (true, false) => $"{left}.EndsWith({Literal(core)})",
                (true, true) => $"{left}.Contains({Literal(core)})",
            };
            return negate ? $"!({said})" : said;
        }

        private string Contains(BinaryExpressionAst binary, bool negate)
        {
            // A list on the left is -in turned round; a member on the left is a collection the sample holds.
            if (Constant(binary.Left) is IEnumerable and not string || binary.Left is ArrayLiteralAst or ArrayExpressionAst)
                return AnyOf(binary.Right, Values(binary.Left), negate);
            string said = $"{Expression(binary.Left)}.Contains({Expression(binary.Right)})";
            return negate ? $"!({said})" : said;
        }

        private string AnyOf(ExpressionAst item, List<object?> values, bool negate)
        {
            if (values.Count == 0) return negate ? "true" : "false";
            string left = Expression(item);
            string said = string.Join(" || ", values.Select(value => $"{left} == {Literal(value)}"));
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
    /// <inheritdoc/>
    public override object Transform(EngineIntrinsics engineIntrinsics, object inputData)
        => (inputData is PSObject wrapped ? wrapped.BaseObject : inputData) is ScriptBlock block
            ? FathomPredicateText.Of(block, engineIntrinsics?.SessionState)
            : inputData;
}
