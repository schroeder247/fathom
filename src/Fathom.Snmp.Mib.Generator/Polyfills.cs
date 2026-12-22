// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
#pragma warning disable IDE0130, MA0048 // each type sits in the framework's own namespace, which is what makes it the framework's type here
using System.Text;
using System.Text.RegularExpressions;

// What the compiler, the shared parser and the emitter name that netstandard2.0 does not carry: a shipped generator
// targets it, and the same sources compile against the real framework in Fathom.Snmp.Core and Fathom.Snmp.Mib.Runtime.
// Each is the framework's own member by its own name, internal to this assembly, and holds only what is used here.
namespace System.Runtime.CompilerServices
{
    /// <summary>What an <c>init</c> accessor and a record need of the framework.</summary>
    internal static class IsExternalInit;
}

namespace System.Text.RegularExpressions
{
    /// <summary>A pattern, stated on the method that answers it; read by <c>SmiParser.Declared</c>.</summary>
    /// <param name="pattern">The pattern.</param>
    /// <param name="options">Its options.</param>
    [AttributeUsage(AttributeTargets.Method)]
    internal sealed class GeneratedRegexAttribute(string pattern, RegexOptions options = RegexOptions.None) : Attribute
    {
        /// <summary>The pattern.</summary>
        public string Pattern { get; } = pattern;

        /// <summary>Its options.</summary>
        public RegexOptions Options { get; } = options;
    }
}

namespace System
{
    /// <summary>A position, from the start or from the end.</summary>
    internal readonly struct Index(int value, bool fromEnd = false)
    {
        /// <summary>The offset into something of <paramref name="length"/>.</summary>
        public int GetOffset(int length) => fromEnd ? length - value : value;

        /// <summary>The position's number.</summary>
        public int Value => value;

        /// <summary>A position from the start.</summary>
        public static implicit operator Index(int value) => new(value);
    }

    /// <summary>Two positions, the end not included.</summary>
    internal readonly struct Range(Index start, Index end)
    {
        /// <summary>Where it begins.</summary>
        public Index Start { get; } = start;

        /// <summary>Where it ends.</summary>
        public Index End { get; } = end;

        /// <summary>From <paramref name="start"/> to the end.</summary>
        public static Range StartAt(Index start) => new(start, new Index(0, fromEnd: true));

        /// <summary>From the start to <paramref name="end"/>.</summary>
        public static Range EndAt(Index end) => new(new Index(0), end);
    }
}

namespace Fathom.Mib.Generator
{
    /// <summary>The framework's newer members, as extensions the same source finds under the same names.</summary>
    internal static class Polyfills
    {
        extension(ArgumentNullException)
        {
            public static void ThrowIfNull(object? argument, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
            {
                if (argument is null) throw new ArgumentNullException(name);
            }
        }

        extension(StringSplitOptions)
        {
            public static StringSplitOptions TrimEntries => (StringSplitOptions)2;
        }

        extension(char)
        {
            public static bool IsAsciiLetterOrDigit(char c) => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9');
        }

        extension(uint)
        {
            public static bool TryParse(string text, IFormatProvider provider, out uint value) => uint.TryParse(text, System.Globalization.NumberStyles.Integer, provider, out value);
        }

        extension(long)
        {
            public static bool TryParse(ReadOnlySpan<char> text, System.Globalization.NumberStyles styles, IFormatProvider provider, out long value) => long.TryParse(text.ToString(), styles, provider, out value);
        }

        extension(Convert)
        {
            public static string ToHexString(byte[] bytes) => BitConverter.ToString(bytes).Replace("-", string.Empty);
        }

        extension(Array)
        {
            public static void Fill<T>(T[] array, T value, int start, int count)
            {
                for (int at = start; at < start + count; at++) array[at] = value;
            }
        }

        extension(MatchCollection matches)
        {
            public IEnumerable<T> Select<T>(Func<Match, T> selector) => matches.Cast<Match>().Select(selector);
        }

        extension(string text)
        {
            public string[] Split(char separator, StringSplitOptions options) => Cut(text.Split(separator), options);

            public int IndexOf(char value, StringComparison comparison) => text.IndexOf(value.ToString(), comparison);

            public bool Contains(char value) => text.IndexOf(value) >= 0;

            public bool Contains(char value, StringComparison comparison) => text.IndexOf(value.ToString(), comparison) >= 0;

            public bool Contains(string value, StringComparison comparison) => text.IndexOf(value, comparison) >= 0;

            // Ordinal is what string.Replace is; the comparison is there because the framework's analyzers ask for one.
            public string Replace(string found, string with, StringComparison comparison) => comparison == StringComparison.Ordinal
                ? text.Replace(found, with)
                : throw new NotSupportedException(comparison.ToString());
        }

        extension(StringBuilder text)
        {
            public StringBuilder AppendLine(IFormatProvider provider, FormattableString line) => text.AppendLine(line.ToString(provider));

            public StringBuilder Append(IFormatProvider provider, FormattableString line) => text.Append(line.ToString(provider));
        }

        extension<TKey, TValue>(Dictionary<TKey, TValue> map)
        {
            public bool TryAdd(TKey key, TValue value)
            {
                if (map.ContainsKey(key)) return false;
                map.Add(key, value);
                return true;
            }
        }

        private static string[] Cut(string[] parts, StringSplitOptions options)
        {
            IEnumerable<string> cut = parts;
            if ((options & StringSplitOptions.TrimEntries) != 0) cut = cut.Select(part => part.Trim());
            if ((options & StringSplitOptions.RemoveEmptyEntries) != 0) cut = cut.Where(part => part.Length > 0);
            return [.. cut];
        }
    }
}
