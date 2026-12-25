// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Fathom.Snmp;

namespace Fathom.Cli;

/// <summary>How a command's records are written.</summary>
internal enum CliOutputFormat
{
    /// <summary>The command's own lines: <c>name = value</c> for a read, as the MIB renders the value.</summary>
    Text,

    /// <summary>Aligned columns with a header.</summary>
    Table,

    /// <summary>One JSON array, an object a record, keyed by the columns.</summary>
    Json,

    /// <summary>JSON Lines: an object a line, each written and flushed as its record arrives -- the form a stream is read in.</summary>
    Jsonl,

    /// <summary>Comma-separated values with a header line (RFC 4180 quoting).</summary>
    Csv,
}

/// <summary>
/// One thing a command found -- a sample, a row, a probe -- as its line of text and as the values of the
/// command's columns, so every format writes the same record.
/// </summary>
/// <param name="Text">The record as a line of text; the values tab-joined when <see langword="null"/>.</param>
/// <param name="Values">One value per column, in the columns' order.</param>
internal sealed record CliRecord(string? Text, params object?[] Values);

/// <summary>
/// <b>Writes a command's records in the format asked for.</b> A record is written as it arrives where the
/// format allows it (text, JSON, JSON Lines, CSV), so a walk prints row one while row two is in flight; a format
/// that needs every record first (aligned columns) writes when it is disposed. JSON is the BCL's own
/// <see cref="Utf8JsonWriter"/>, one object a record -- in one array that closes when the command ends, or a line
/// each, which a reader of a stream that never ends can parse as it comes. CSV has no writer in the BCL, and RFC
/// 4180's one rule — quote a field holding a comma, a quote or a line break, doubling its quotes — is the dozen
/// lines below.
/// </summary>
internal abstract class CliRecordWriter : IAsyncDisposable
{
    /// <summary>The writer for <paramref name="format"/>.</summary>
    /// <param name="format">The format.</param>
    /// <param name="output">Where it writes.</param>
    /// <param name="columns">The command's columns, in order.</param>
    /// <param name="textHeader">Whether text starts with the columns, tab-joined (a table's rows are lines of cells).</param>
    /// <param name="width">How many characters a line of the screen holds; aligned columns that need more are written in parts, one under another. <see langword="null"/> for a file or a pipe, whose lines are whole.</param>
    /// <param name="keys">How many of the leading columns say which row it is, and so start every part.</param>
    public static CliRecordWriter Create(CliOutputFormat format, TextWriter output, IReadOnlyList<string> columns, bool textHeader = false, int? width = null, int keys = 1) => format switch
    {
        CliOutputFormat.Text => new TextWriterOfRecords(output, columns, textHeader),
        CliOutputFormat.Table => new AlignedWriter(output, columns, width ?? int.MaxValue, keys),
        CliOutputFormat.Json => new JsonArrayWriter(output, columns),
        CliOutputFormat.Jsonl => new JsonLinesWriter(output, columns),
        CliOutputFormat.Csv => new CsvWriter(output, columns),
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, null),
    };

    /// <summary>Write one record.</summary>
    /// <param name="record">The record.</param>
    public abstract Task WriteAsync(CliRecord record);

    /// <summary>A line only text carries -- a <c># core-1</c> heading over a target's table -- which every other format carries as a column.</summary>
    /// <param name="line">The line.</param>
    public virtual Task CommentAsync(string line) => Task.CompletedTask;

    /// <inheritdoc/>
    public virtual ValueTask DisposeAsync() => ValueTask.CompletedTask;

    /// <summary>
    /// A value as text: invariant, so a number reads the same on every machine, and a time as its instant in UTC in
    /// ISO 8601's round-trip form (<c>2026-12-04T06:35:11.0493590Z</c>), which sorts as text and parses everywhere.
    /// </summary>
    /// <param name="value">The value.</param>
    protected static string Text(object? value) => value switch
    {
        null => string.Empty,
        bool flag => flag ? "true" : "false",
        DateTimeOffset at => at.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty,
    };

    /// <summary>A value as a person reads it at a terminal: <see cref="Text"/>, a device's control characters escaped. JSON and CSV carry them as they are.</summary>
    /// <param name="value">The value.</param>
    private static string Shown(object? value) => SnmpText.Escape(Text(value));

    private sealed class TextWriterOfRecords(TextWriter output, IReadOnlyList<string> columns, bool header) : CliRecordWriter
    {
        private bool _headed = !header;

        public override async Task WriteAsync(CliRecord record)
        {
            if (!_headed)
            {
                _headed = true;
                await output.WriteLineAsync(string.Join('\t', columns)).ConfigureAwait(false);
            }

            await output.WriteLineAsync(record.Text is { } text ? SnmpText.Escape(text, keepLines: true) : string.Join('\t', record.Values.Select(Shown))).ConfigureAwait(false);
        }

        public override Task CommentAsync(string line) => output.WriteLineAsync(line);
    }

    private sealed class AlignedWriter(TextWriter output, IReadOnlyList<string> columns, int width, int keys) : CliRecordWriter
    {
        private readonly List<string[]> _rows = [];

        public override Task WriteAsync(CliRecord record)
        {
            _rows.Add([.. record.Values.Select(Shown)]);
            return Task.CompletedTask;
        }

        public override async ValueTask DisposeAsync()
        {
            int[] widths = [.. columns.Select((column, i) => _rows.Select(row => row[i].Length).Append(column.Length).Max())];
            // As many columns as the line holds, then the next ones under them behind the same keys, as snmptable -Cw does: a
            // line the terminal wraps is no table. A column wider than the line is written whole, on its own.
            for (int next = Math.Min(keys, columns.Count), part = 0; next < columns.Count || part == 0; part++)
            {
                List<int> shown = [.. Enumerable.Range(0, Math.Min(keys, columns.Count))];
                int used = shown.Sum(i => widths[i] + 2) - 2;
                for (int first = next; next < columns.Count && (next == first || used + 2 + widths[next] <= width); next++)
                {
                    used += 2 + widths[next];
                    shown.Add(next);
                }

                if (part > 0) await output.WriteLineAsync().ConfigureAwait(false);
                await WriteRowAsync(columns, shown).ConfigureAwait(false);
                foreach (string[] row in _rows) await WriteRowAsync(row, shown).ConfigureAwait(false);
            }

            await base.DisposeAsync().ConfigureAwait(false);

            Task WriteRowAsync(IReadOnlyList<string> cells, List<int> shown)
                => output.WriteLineAsync(string.Join("  ", shown.Select(i => cells[i].PadRight(widths[i]))).TrimEnd());
        }
    }

    /// <summary>One record as one JSON object, keyed by the columns: a number as a number, a time as text, nothing as <c>null</c>.</summary>
    private abstract class JsonWriter(IReadOnlyList<string> columns) : CliRecordWriter
    {
        private readonly ArrayBufferWriter<byte> _buffer = new();

        protected string Object(CliRecord record)
        {
            _buffer.ResetWrittenCount();
            using (var json = new Utf8JsonWriter(_buffer))
            {
                json.WriteStartObject();
                for (int i = 0; i < columns.Count; i++)
                {
                    json.WritePropertyName(columns[i]);
                    switch (record.Values[i])
                    {
                        case null: json.WriteNullValue(); break;
                        case bool flag: json.WriteBooleanValue(flag); break;
                        case long number: json.WriteNumberValue(number); break;
                        // Every digit, as JSON's grammar allows: a Counter64 past 2^53 is exact in the text, and a
                        // reader that keeps numbers as doubles asks its parser for the decimal or the big integer.
                        case ulong number: json.WriteNumberValue(number); break;
                        case int number: json.WriteNumberValue(number); break;
                        case double number: json.WriteNumberValue(number); break;
                        case DateTimeOffset at: json.WriteStringValue(Text(at)); break;
                        case var other: WriteText(json, other); break;
                    }
                }

                json.WriteEndObject();
            }

            return Encoding.UTF8.GetString(_buffer.WrittenSpan);
        }

        // A value that writes UTF-8 itself (every SMI value, Oid, Varbind, IPAddress, TimeSpan) goes straight into the
        // writer's encoding, with no string between the value and the JSON; it is the same text Text() gives, which the
        // wire's own tests hold it to. Longer than the stack buffer, or without the interface, it is written as Text().
        private static void WriteText(Utf8JsonWriter json, object value)
        {
            Span<byte> utf8 = stackalloc byte[256];
            if (value is IUtf8SpanFormattable formattable && formattable.TryFormat(utf8, out int written, default, CultureInfo.InvariantCulture))
                json.WriteStringValue(utf8[..written]);
            else
                json.WriteStringValue(Text(value));
        }
    }

    private sealed class JsonArrayWriter(TextWriter output, IReadOnlyList<string> columns) : JsonWriter(columns)
    {
        private bool _started;

        public override async Task WriteAsync(CliRecord record)
        {
            string json = Object(record);
            await output.WriteAsync(_started ? ",\n" : "[\n").ConfigureAwait(false);
            _started = true;
            await output.WriteAsync(json).ConfigureAwait(false);
        }

        public override async ValueTask DisposeAsync()
        {
            await output.WriteLineAsync(_started ? "\n]" : "[]").ConfigureAwait(false);
            await base.DisposeAsync().ConfigureAwait(false);
        }
    }

    private sealed class JsonLinesWriter(TextWriter output, IReadOnlyList<string> columns) : JsonWriter(columns)
    {
        public override async Task WriteAsync(CliRecord record)
        {
            await output.WriteLineAsync(Object(record)).ConfigureAwait(false);
            await output.FlushAsync().ConfigureAwait(false);
        }
    }

    private sealed class CsvWriter(TextWriter output, IReadOnlyList<string> columns) : CliRecordWriter
    {
        private bool _headed;

        public override async Task WriteAsync(CliRecord record)
        {
            await HeadAsync().ConfigureAwait(false);
            await output.WriteLineAsync(string.Join(',', record.Values.Select(value => Field(Text(value))))).ConfigureAwait(false);
        }

        public override async ValueTask DisposeAsync()
        {
            await HeadAsync().ConfigureAwait(false);                // a CSV of no rows is still its header
            await base.DisposeAsync().ConfigureAwait(false);
        }

        private async Task HeadAsync()
        {
            if (_headed) return;
            _headed = true;
            await output.WriteLineAsync(string.Join(',', columns.Select(Field))).ConfigureAwait(false);
        }

        private static string Field(string text)
            => text.AsSpan().IndexOfAny(",\"\r\n") < 0 ? text : $"\"{text.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
    }
}
