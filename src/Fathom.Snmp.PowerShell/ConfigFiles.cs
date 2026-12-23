// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections;
using System.Globalization;
using System.Management.Automation;
using Microsoft.Extensions.Configuration;

namespace Fathom.PowerShell;

/// <summary>
/// The config as a file in any format .NET's config reads — YAML, JSON and INI by extension, an environment
/// file (<c>.env</c>: <c>Fathom__…=value</c>, as <c>docker run --env-file</c> and systemd's <c>EnvironmentFile</c> take it),
/// or a key-per-file directory (<c>-Format KeyPerFile</c>, as Docker and Kubernetes mount secrets) — the session's own
/// config when none is given. <b>Credentials are redacted unless you ask for them.</b>
/// </summary>
/// <remarks>
/// A file is a thing that gets committed, pasted into a ticket and attached to an email, so the safe form is
/// the one that composes and the round-trippable one is asked for by name (<c>-IncludeSecret</c>). This is
/// the same rule the <c>/config</c> endpoint follows; defect id C1 named this cmdlet as "the same leak by
/// another door", and for a while it still was.
/// </remarks>
[Cmdlet(VerbsData.Export, "FathomConfig", SupportsShouldProcess = true)]
public sealed class ExportFathomConfigCommand : FathomCmdlet
{
    /// <summary>The config to write — a hashtable is one; the session's own when none is given.</summary>
    [Parameter(ValueFromPipeline = true)]
    [FathomConfigTransformation]
    public FathomConfig? InputObject { get; set; }

    /// <summary>The file, or for <c>-Format KeyPerFile</c> the directory.</summary>
    [Parameter(Mandatory = true, Position = 0)]
    public string Path { get; set; } = string.Empty;

    /// <summary>The format; by default the file's extension says it (<c>.yaml</c>, <c>.yml</c>, <c>.json</c>, <c>.ini</c>, <c>.env</c>).</summary>
    [Parameter]
    public FathomConfigFormat? Format { get; set; }

    /// <summary>
    /// Write the credentials as they are, so the file can be read back by <c>Set-FathomConfig -Path</c> or
    /// <c>New-FathomConfig</c> and compose the same tree. Without it every secret is written as <c>***</c> and the file is a description
    /// of the estate rather than a working config.
    /// </summary>
    [Parameter]
    public SwitchParameter IncludeSecret { get; set; }

    /// <summary>Refuse to replace a file that is already there, as <c>Export-Csv -NoClobber</c> does.</summary>
    [Parameter]
    public SwitchParameter NoClobber { get; set; }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        string path = GetUnresolvedProviderPathFromPSPath(Path);
        FathomConfig configuration = InputObject ?? Session.Options;
        if (NoClobber && File.Exists(path))
        {
            ThrowTerminatingError(new ErrorRecord(
                new IOException($"'{path}' already exists, and -NoClobber says not to replace it"), "ConfigExists", ErrorCategory.ResourceExists, path));
            return;
        }

        if (!ShouldProcess(path, IncludeSecret ? "Write the config, credentials included" : "Write the config, credentials redacted")) return;
        try
        {
            FathomConfigFiles.Write(configuration, path, Format ?? FathomConfigFiles.FormatOf(path), IncludeSecret.IsPresent);
        }
        catch (Exception refused) when (refused is ArgumentException or IOException or FormatException)
        {
            ThrowTerminatingError(new ErrorRecord(refused, "ConfigNotWritten", ErrorCategory.WriteError, path));
        }
    }
}

/// <summary>The formats .NET's config reads, as <c>Export-FathomConfig</c> writes them.</summary>
public enum FathomConfigFormat
{
    /// <summary>YAML (<c>.yaml</c>, <c>.yml</c>), read with <c>Fathom.Snmp.Configuration</c>.</summary>
    Yaml,

    /// <summary>JSON (<c>.json</c>).</summary>
    Json,

    /// <summary>INI (<c>.ini</c>): a section per parent key, <c>Key=value</c> beneath it.</summary>
    Ini,

    /// <summary>An environment file (<c>.env</c>): <c>Fathom__…=value</c>, for <c>docker run --env-file</c> or systemd's <c>EnvironmentFile</c>.</summary>
    Environment,

    /// <summary>A directory of one file per key, named <c>Fathom__…</c>: how Docker and Kubernetes mount secrets.</summary>
    KeyPerFile,
}

/// <summary>
/// Reading and writing the config as a file. Reading is the framework's own providers, one per format, with the
/// environment over the file as a host has it; writing is the inverse of each, so what is written reads back the same.
/// </summary>
internal static class FathomConfigFiles
{
    private static readonly System.Text.Json.JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>
    /// The config in a file, read the one way every face reads one (<see cref="FathomConfigFile.Read"/>): the
    /// file in any format, its environment's overlay, the environment's variables and the credentials directory, followed
    /// as they change. The root, so a config made from it names each key's source.
    /// </summary>
    /// <param name="path">The file, or the key-per-file directory.</param>
    /// <param name="reloadOnChange">Whether the files are followed as they are saved.</param>
    public static IConfigurationRoot Read(string path, bool reloadOnChange = true) => FathomConfigFile.Read(path, reloadOnChange);

    /// <summary>
    /// JSON text, read by the framework's JSON provider: the config's own shape, or a whole file's with its
    /// <c>Fathom</c> root, read as that section (<c>Fathom</c> is never a key of the config, so the two cannot be confused).
    /// </summary>
    /// <param name="json">The text.</param>
    /// <exception cref="FormatException">The text is not JSON.</exception>
    public static IConfiguration FromJson(string json)
    {
        IConfigurationRoot root = new ConfigurationBuilder().AddJsonStream(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json))).Build();
        return root.GetSection(FathomConfig.Section) is { } section && section.Exists() ? section : root;
    }

    /// <summary>The format a path's extension says; a path with none, or one no format has, is refused naming the formats.</summary>
    /// <param name="path">The file.</param>
    public static FathomConfigFormat FormatOf(string path) => System.IO.Path.GetExtension(path).ToUpperInvariant() switch
    {
        ".YAML" or ".YML" => FathomConfigFormat.Yaml,
        ".JSON" => FathomConfigFormat.Json,
        ".INI" => FathomConfigFormat.Ini,
        ".ENV" => FathomConfigFormat.Environment,
        _ => throw new ArgumentException(
            $"'{path}': the extension says no format; use .yaml, .yml, .json, .ini or .env, or say -Format (KeyPerFile for a directory)", nameof(path)),
    };

    /// <summary>Write the config in a format, redacted unless the caller asked for the secrets.</summary>
    /// <param name="configuration">The config.</param>
    /// <param name="path">The file, or for <see cref="FathomConfigFormat.KeyPerFile"/> the directory.</param>
    /// <param name="format">The format.</param>
    /// <param name="includeSecret">Whether the credentials are written as they are.</param>
    public static void Write(FathomConfig configuration, string path, FathomConfigFormat format, bool includeSecret)
    {
        IReadOnlyDictionary<string, object?> said = includeSecret
            ? FathomConfig.ToDictionary(configuration)
            : FathomConfig.ToRedactedDictionary(configuration);
        var whole = new Dictionary<string, object?> { [FathomConfig.Section] = said };
        switch (format)
        {
            case FathomConfigFormat.Yaml:
                WriteText(path, new YamlDotNet.Serialization.SerializerBuilder().WithQuotingNecessaryStrings().Build().Serialize(whole), includeSecret);
                break;
            case FathomConfigFormat.Json:
                WriteText(path, System.Text.Json.JsonSerializer.Serialize(whole, Indented), includeSecret);
                break;
            case FathomConfigFormat.Ini:
                WriteText(path, Ini(Keys(whole)), includeSecret);
                break;
            case FathomConfigFormat.Environment:
                WriteText(path, string.Concat(Keys(whole).Select(key => $"{string.Join("__", key.Path)}={OneLine(key)}{Environment.NewLine}")), includeSecret);
                break;
            case FathomConfigFormat.KeyPerFile:
                KeyPerFile(path, Keys(whole), includeSecret);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(format), format, "not a format the config is written in");
        }
    }

    /// <summary>The config's dictionary as the shell's own ordered hashtables and arrays.</summary>
    /// <param name="value">The dictionary, or any value in it.</param>
    public static object? Ordered(object? value)
    {
        switch (value)
        {
            case IReadOnlyDictionary<string, object?> map:
                var ordered = new System.Collections.Specialized.OrderedDictionary(StringComparer.OrdinalIgnoreCase);
                foreach ((string key, object? item) in map) ordered[key] = Ordered(item);
                return ordered;
            case IDictionary dictionary:
                var copy = new System.Collections.Specialized.OrderedDictionary(StringComparer.OrdinalIgnoreCase);
                foreach (DictionaryEntry entry in dictionary) copy[entry.Key] = Ordered(entry.Value);
                return copy;
            case string text:
                return text;
            case IEnumerable items:
                return items.Cast<object?>().Select(Ordered).ToArray();
            default:
                return value;
        }
    }

    // Every leaf, in order, with its path and its text as the providers read it back: a boolean as .NET writes one.
    private static IEnumerable<(string[] Path, string Value)> Keys(object? node, string[]? path = null)
    {
        path ??= [];
        switch (node)
        {
            case IEnumerable<KeyValuePair<string, object?>> map:
                foreach ((string key, object? item) in map)
                    foreach ((string[] Path, string Value) leaf in Keys(item, [.. path, key])) yield return leaf;
                break;
            case string text:
                yield return (path, text);
                break;
            case IEnumerable items:
                int index = 0;
                foreach (object? item in items)
                    foreach ((string[] Path, string Value) leaf in Keys(item, [.. path, (index++).ToString(System.Globalization.CultureInfo.InvariantCulture)])) yield return leaf;
                break;
            case IFormattable formattable:
                yield return (path, formattable.ToString(null, System.Globalization.CultureInfo.InvariantCulture));
                break;
            case { } other:
                yield return (path, other.ToString() ?? string.Empty);
                break;
        }
    }

    // INI as Microsoft's provider reads it: a section per parent path, Key=value beneath it; a value the provider would
    // trim or unquote is quoted once, which it takes off again.
    private static string Ini(IEnumerable<(string[] Path, string Value)> keys)
    {
        var text = new System.Text.StringBuilder();
        string? section = null;
        foreach ((string[] Path, string Value) key in keys)
        {
            // A value can be quoted and a key cannot: the provider trims the name before the '=', and reads a line that
            // starts as a comment or a section as one. So a name it would read as another is refused (beta PSB-015).
            string name = key.Path[^1];
            if (key.Path.FirstOrDefault(part => part.Length != part.Trim().Length) is { } spaced)
                throw new FormatException($"{string.Join(':', key.Path)}: the name '{spaced}' begins or ends with a space, which INI does not keep; write YAML or JSON");
            if (name.Contains('=', StringComparison.Ordinal) || name is [';' or '#' or '/' or '[', ..])
                throw new FormatException($"{string.Join(':', key.Path)}: the name '{name}' cannot be a key in INI, which reads '=' as its end and ';', '#', '/' or '[' at its start as something else; write YAML or JSON");
            string parent = string.Join(':', key.Path[..^1]);
            if (parent != section)
            {
                if (section is not null) text.Append('\n');
                text.Append('[').Append(parent).Append("]\n");
                section = parent;
            }

            string value = OneLine(key);
            bool quoted = value.Length > 0 && (char.IsWhiteSpace(value[0]) || char.IsWhiteSpace(value[^1]) || (value.Length > 1 && value[0] == '"' && value[^1] == '"'));
            text.Append(name).Append('=').Append(quoted ? $"\"{value}\"" : value).Append('\n');
        }

        return text.ToString();
    }

    // A directory of one file per key, as Docker and Kubernetes mount secrets: new, or empty, so no key from before stays.
    private static void KeyPerFile(string directory, IEnumerable<(string[] Path, string Value)> keys, bool secret)
    {
        if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any())
            throw new IOException($"'{directory}' is not empty; a key-per-file directory is written whole, so name a new or empty one");
        Directory.CreateDirectory(directory);
        if (secret && !OperatingSystem.IsWindows()) File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        foreach ((string[] Path, string Value) key in keys)
        {
            string name = string.Join("__", key.Path);
            if (name.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException($"{string.Join(':', key.Path)}: the key cannot be a file name; write this config as YAML, JSON or INI", nameof(keys));
            WriteText(System.IO.Path.Combine(directory, name), key.Value, secret);
        }
    }

    // A file holding credentials is its owner's alone on a system with modes (0600), however the umask is set and
    // whether or not the file was there before; one without credentials is written as any other file. On Windows a
    // file takes its folder's permissions, which in a user's profile are the user's.
    // Created with that mode, so credentials never sit in a file anyone else may read.
    // Written whole beside the file and then renamed over it: a full disk or a kill leaves the old file as it was, and
    // whoever follows the file never reads half of one (beta PSX-029).
    private static void WriteText(string path, string text, bool secret)
    {
        // Through a link to the file it names: renaming over the link would leave a file in its place.
        string whole = File.Exists(path) && File.ResolveLinkTarget(path, returnFinalTarget: true) is { } linked ? linked.FullName : System.IO.Path.GetFullPath(path);
        string staging = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(whole)!, $".{System.IO.Path.GetFileName(whole)}.{Guid.NewGuid():N}.tmp");
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
        {
            if (secret) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            else if (File.Exists(whole)) options.UnixCreateMode = File.GetUnixFileMode(whole);
        }

        try
        {
            using (var stream = new FileStream(staging, options))
            {
                stream.Write(System.Text.Encoding.UTF8.GetBytes(text));
                stream.Flush(flushToDisk: true);
            }

            File.Move(staging, whole, overwrite: true);
        }
        catch
        {
            File.Delete(staging);
            throw;
        }
    }

    // A line-based format holds a value of one line; a value of more is refused naming its key.
    private static string OneLine((string[] Path, string Value) key)
        => key.Value.AsSpan().ContainsAny('\r', '\n')
            ? throw new FormatException($"{string.Join(':', key.Path)}: a value of more than one line cannot be written as INI or an environment file; write YAML or JSON")
            : key.Value;
}

/// <summary>
/// <b>One <c>-Variables</c> item</b>: an object's name or OID, which is a variable of that one object named after it, or a
/// hashtable of the variable's own keys -- <c>@{ Name = 'cpu'; Objects = 'hrProcessorLoad'; Interval = '00:00:30' }</c> --
/// bound as the file's <c>Variables:</c> entry is, so an unknown key is refused by its name.
/// </summary>
internal static class FathomVariableArgument
{
    public static SnmpVariableOptions Of(object? item) => (item is PSObject wrapped ? wrapped.BaseObject : item) switch
    {
        string @object => new SnmpVariableOptions { Name = @object, Objects = { @object } },
        IDictionary keys => Bound(keys),
        null => throw new ArgumentException("a variable is an object's name, or a hashtable of its keys (Name, Objects, Interval, Stagger); not $null"),
        var other => throw new ArgumentException($"a variable is an object's name, or a hashtable of its keys (Name, Objects, Interval, Stagger); not a {other.GetType().Name}"),
    };

    // The keys that are lists: one value is a list of one, as the shell treats a lone item everywhere else.
    private static readonly string[] Lists = [nameof(SnmpVariableOptions.Objects), nameof(SnmpVariableOptions.Policies), nameof(SnmpVariableOptions.Exempt)];

    // The keys that are intervals.
    private static readonly string[] Intervals = [nameof(SnmpVariableOptions.Interval), nameof(SnmpVariableOptions.Stagger)];

    private static SnmpVariableOptions Bound(IDictionary said)
    {
        var keys = new Hashtable(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry entry in said)
        {
            object? value = entry.Value is PSObject wrapped ? wrapped.BaseObject : entry.Value;
            string key = entry.Key.ToString()!;
            // An interval said as an operator says one ('30s'), the way every interval parameter binds it.
            if (value is string text && Intervals.Contains(key, StringComparer.OrdinalIgnoreCase)) value = IntervalTransformationAttribute.Parse(text).ToString("c", CultureInfo.InvariantCulture);
            keys[key] = value is string one && Lists.Contains(key, StringComparer.OrdinalIgnoreCase) ? new object[] { one } : value;
        }

        var variable = new SnmpVariableOptions();
        try
        {
            FathomConfig.ToConfiguration(keys).Bind(variable, binder => binder.ErrorOnUnknownConfiguration = true);
        }
        catch (InvalidOperationException refused)
        {
            throw new ArgumentException($"the variable {{ {string.Join("; ", said.Keys.Cast<object>().Select(key => key.ToString()).Order(StringComparer.Ordinal))} }} does not bind: {refused.Message}", refused);
        }

        if (variable.Objects.Count == 0) throw new ArgumentException("a variable names the objects it pulls: Objects = 'sysUpTime', 'ifTable'");
        variable.Name ??= variable.Objects[0];
        return variable;
    }
}
