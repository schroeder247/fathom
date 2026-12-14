// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections;
using System.Globalization;
using System.Management.Automation.Language;
using System.Text;
using Microsoft.Extensions.Configuration;

namespace Fathom.PowerShell;

/// <summary>
/// <b>The configuration as a PowerShell data file</b> (<c>.psd1</c>): the hashtable a script writes and
/// <c>Set-FathomContext -Properties</c> takes, kept in a file. <c>Export-FathomConfiguration -Path fathom.psd1</c> writes
/// one, and <c>Set-FathomContext -Path</c> and <c>Import-FathomConfiguration -Path</c> read one back as they read YAML —
/// its environment's overlay beside it, the environment and a credentials directory over it, followed as it is saved — so
/// a configuration taken from a session is a file to run again, in the shell's own notation.
/// </summary>
/// <remarks>
/// Read as <c>Import-PowerShellDataFile</c> reads one: parsed, never run, and refused unless it is one hashtable of literals
/// (text, numbers, <c>$true</c>, <c>$false</c>, <c>$null</c>, <c>@()</c>, <c>@{}</c>), so a configuration file can never
/// execute anything. The hashtable is the configuration's own shape, without a file's <c>Fathom</c> root; one that holds a
/// <c>Fathom</c> key alone is read as that root, as a JSON file's is.
/// </remarks>
internal static class FathomDataFile
{
    /// <summary>The format the configuration reader is given for <c>.psd1</c>.</summary>
    public static readonly IReadOnlyDictionary<string, FathomConfigurationFileFormat> Formats = new Dictionary<string, FathomConfigurationFileFormat>(StringComparer.OrdinalIgnoreCase)
    {
        [".psd1"] = (files, path, optional, reloadOnChange) => new Source { FileProvider = files, Path = path, Optional = optional, ReloadOnChange = reloadOnChange },
    };

    /// <summary>The keys a data file holds, flattened under <c>Fathom</c> as every configuration provider flattens its file.</summary>
    /// <param name="text">The file's text.</param>
    /// <param name="name">The file, for the reason a refusal gives.</param>
    /// <exception cref="FormatException">It does not parse, is not one hashtable, or holds something that is not a literal.</exception>
    public static Dictionary<string, string?> Read(string text, string name)
    {
        ScriptBlockAst script = Parser.ParseInput(text, out _, out ParseError[] errors);
        if (errors.Length > 0)
            throw new FormatException($"{name}, line {errors[0].Extent.StartLineNumber}: {errors[0].Message}");

        if (script is not { ParamBlock: null, BeginBlock: null, ProcessBlock: null, EndBlock.Statements: [PipelineAst { PipelineElements: [CommandExpressionAst { Expression: HashtableAst table }] }] })
            throw new FormatException($"{name} is not a PowerShell data file: it holds one hashtable, @{{ … }}, and nothing else");

        object value;
        try { value = table.SafeGetValue(); }
        catch (InvalidOperationException dynamic)
        {
            throw new FormatException($"{name}: a data file holds literals only (text, numbers, $true, $false, $null, @() and @{{}}), never an expression or a command; {dynamic.Message}", dynamic);
        }

        var keys = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        Hashtable read = (Hashtable)value;
        bool rooted = read.Count == 1 && read.Keys.Cast<object>().Single() is string only && only.Equals(FathomConfiguration.Section, StringComparison.OrdinalIgnoreCase) && read[only] is Hashtable;
        Flatten(rooted ? read.Values.Cast<object>().Single() : read, FathomConfiguration.Section, keys);
        return keys;
    }

    /// <summary>The configuration as a data file's text: a hashtable literal, its secrets as the dictionary holds them.</summary>
    /// <param name="configuration">The configuration's dictionary, the shape a hashtable takes.</param>
    public static string Write(IReadOnlyDictionary<string, object?> configuration)
    {
        var text = new StringBuilder()
            .Append("# Fathom configuration, written by Export-FathomConfiguration. Run it again with\n")
            .Append("#   Set-FathomContext -Path <this file>\n")
            .Append("# or read it, change it in a script, and hand it over:\n")
            .Append("#   $config = Import-PowerShellDataFile <this file>; Set-FathomContext -Properties $config\n");
        Render(configuration, 0, text);
        return text.Append('\n').ToString();
    }

    private static void Flatten(object? node, string path, Dictionary<string, string?> keys)
    {
        switch (node)
        {
            case null:
                break;
            case IDictionary map:
                foreach (DictionaryEntry entry in map)
                    Flatten(entry.Value, ConfigurationPath.Combine(path, Convert.ToString(entry.Key, CultureInfo.InvariantCulture) ?? string.Empty), keys);
                break;
            case string text:
                keys[path] = text;
                break;
            case IEnumerable items:
                int index = 0;
                foreach (object? item in items) Flatten(item, ConfigurationPath.Combine(path, (index++).ToString(CultureInfo.InvariantCulture)), keys);
                break;
            case IFormattable number:
                keys[path] = number.ToString(null, CultureInfo.InvariantCulture);
                break;
            default:
                keys[path] = node.ToString();                                                   // a switch: True, False, as the binder reads one
                break;
        }
    }

    // A value as PowerShell writes it: a map a key a line, a list of names on one line, text in single quotes.
    private static void Render(object? value, int indent, StringBuilder text)
    {
        string pad = new(' ', indent);
        switch (value)
        {
            case IReadOnlyDictionary<string, object?> map:
                if (map.Count == 0) { text.Append("@{}"); break; }
                if (indent > 0 && map.Values.All(item => item is string || item is not IEnumerable) && Inline(map) is { } row && indent + row.Length <= 110)
                {
                    text.Append(row);                                                         // a row of plain values reads on one line
                    break;
                }

                text.Append("@{\n");
                foreach ((string key, object? item) in map)
                {
                    text.Append(pad).Append("    ").Append(Key(key)).Append(" = ");
                    Render(item, indent + 4, text);
                    text.Append('\n');
                }

                text.Append(pad).Append('}');
                break;
            case string literal:
                text.Append(Quoted(literal));
                break;
            case IEnumerable items:
                object?[] list = [.. items.Cast<object?>()];
                if (list.All(item => item is not IEnumerable || item is string))
                {
                    text.Append("@(").Append(string.Join(", ", list.Select(Scalar))).Append(')');
                    break;
                }

                text.Append("@(\n");
                foreach (object? item in list)
                {
                    text.Append(pad).Append("    ");
                    Render(item, indent + 4, text);
                    text.Append('\n');
                }

                text.Append(pad).Append(')');
                break;
            default:
                text.Append(Scalar(value));
                break;
        }
    }

    private static string Inline(IReadOnlyDictionary<string, object?> map)
        => "@{ " + string.Join("; ", map.Select(entry => $"{Key(entry.Key)} = {Scalar(entry.Value)}")) + " }";

    private static string Scalar(object? value) => value switch
    {
        null => "$null",
        bool truth => truth ? "$true" : "$false",
        string literal => Quoted(literal),
        IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
        _ => Quoted(value.ToString() ?? string.Empty),
    };

    // Text in single quotes, which PowerShell reads as it is written: no variable, no escape, a quote doubled.
    private static string Quoted(string literal) => "'" + literal.Replace("'", "''", StringComparison.Ordinal) + "'";

    // A key as a hashtable writes one: a plain word bare, anything else (dc-a, 10.0.0.0/8) in quotes.
    private static string Key(string key)
        => key.Length > 0 && (char.IsAsciiLetter(key[0]) || key[0] == '_') && key.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') ? key : Quoted(key);

    private sealed class Source : FileConfigurationSource
    {
        public override IConfigurationProvider Build(IConfigurationBuilder builder)
        {
            EnsureDefaults(builder);
            return new Provider(this);
        }
    }

    private sealed class Provider(Source source) : FileConfigurationProvider(source)
    {
        public override void Load(Stream stream)
        {
            using var reader = new StreamReader(stream, detectEncodingFromByteOrderMarks: true);
            Data = Read(reader.ReadToEnd(), Source.Path ?? "the data file");
        }
    }
}
