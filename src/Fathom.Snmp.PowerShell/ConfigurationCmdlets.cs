// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections;
using System.Management.Automation;
using Microsoft.Extensions.Configuration;

namespace Fathom.PowerShell;

/// <summary>
/// The configuration as a file in any format .NET's configuration reads — YAML, JSON and INI by extension, an environment
/// file (<c>.env</c>: <c>Fathom__…=value</c>, as <c>docker run --env-file</c> and systemd's <c>EnvironmentFile</c> take it),
/// or a key-per-file directory (<c>-Format KeyPerFile</c>, as Docker and Kubernetes mount secrets) — the session's own
/// configuration when none is given. <b>Credentials are redacted unless you ask for them.</b>
/// </summary>
/// <remarks>
/// A file is a thing that gets committed, pasted into a ticket and attached to an email, so the safe form is
/// the one that composes and the round-trippable one is asked for by name (<c>-IncludeSecret</c>). This is
/// the same rule the <c>/configuration</c> endpoint follows; defect id C1 named this cmdlet as "the same leak by
/// another door", and for a while it still was.
/// </remarks>
[Cmdlet(VerbsData.Export, "FathomConfiguration", SupportsShouldProcess = true)]
public sealed class ExportFathomConfigurationCommand : FathomCmdlet
{
    /// <summary>The configuration to write — a hashtable is one; the session's own when none is given.</summary>
    [Parameter(ValueFromPipeline = true)]
    [FathomConfigurationTransformation]
    public FathomConfiguration? Configuration { get; set; }

    /// <summary>The file, or for <c>-Format KeyPerFile</c> the directory.</summary>
    [Parameter(Mandatory = true, Position = 0)]
    public string Path { get; set; } = string.Empty;

    /// <summary>The format; by default the file's extension says it (<c>.yaml</c>, <c>.yml</c>, <c>.json</c>, <c>.ini</c>, <c>.env</c>).</summary>
    [Parameter]
    public FathomConfigurationFormat? Format { get; set; }

    /// <summary>
    /// Write the credentials as they are, so the file can be read back by <c>Import-FathomConfiguration</c> and
    /// compose the same tree. Without it every secret is written as <c>***</c> and the file is a description
    /// of the estate rather than a working configuration.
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
        FathomConfiguration configuration = Configuration ?? Session.Options;
        if (NoClobber && File.Exists(path))
        {
            ThrowTerminatingError(new ErrorRecord(
                new IOException($"'{path}' already exists, and -NoClobber says not to replace it"), "ConfigurationExists", ErrorCategory.ResourceExists, path));
            return;
        }

        if (!ShouldProcess(path, IncludeSecret ? "Write the configuration, credentials included" : "Write the configuration, credentials redacted")) return;
        try
        {
            FathomConfigurationFiles.Write(configuration, path, Format ?? FathomConfigurationFiles.FormatOf(path), IncludeSecret.IsPresent);
        }
        catch (Exception refused) when (refused is ArgumentException or IOException or FormatException)
        {
            ThrowTerminatingError(new ErrorRecord(refused, "ConfigurationNotWritten", ErrorCategory.WriteError, path));
        }
    }
}

/// <summary>
/// <b>A configuration from wherever it is</b> — a file in any format .NET's configuration reads (YAML, JSON or INI by
/// extension, or a key-per-file directory), read where it lies with <c>Fathom__…</c> environment variables over it as a
/// host reads its own; a hashtable declared in the shell; or JSON text. Each is read by its provider into the one
/// <see cref="IConfiguration"/>, and bound and checked as a file is.
/// </summary>
[Cmdlet(VerbsData.Import, "FathomConfiguration", DefaultParameterSetName = "Path")]
[OutputType(typeof(FathomConfiguration))]
public sealed class ImportFathomConfigurationCommand : PSCmdlet
{
    /// <summary>The file, or a key-per-file directory.</summary>
    [Parameter(Mandatory = true, Position = 0, ParameterSetName = "Path", ValueFromPipeline = true, ValueFromPipelineByPropertyName = true)]
    [Alias("PSPath", "FullName")]
    public string Path { get; set; } = string.Empty;

    /// <summary>The configuration as a hashtable, in the shape <c>Set-FathomContext -Properties</c> takes.</summary>
    [Parameter(Mandatory = true, ParameterSetName = "Properties")]
    [ConfigurationTransformation]
    public IConfiguration Properties { get; set; } = null!;

    /// <summary>
    /// The configuration as JSON text: its own shape, as <c>Get-FathomConfiguration -AsHashtable | ConvertTo-Json</c> writes
    /// it, or a whole file's, its <c>Fathom</c> root and all.
    /// </summary>
    [Parameter(Mandatory = true, ParameterSetName = "Json")]
    public string Json { get; set; } = string.Empty;

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        try
        {
            IConfiguration section = ParameterSetName switch
            {
                "Properties" => Properties,
                "Json" => FathomConfigurationFiles.FromJson(Json),
                _ => FathomConfigurationFiles.Read(GetUnresolvedProviderPathFromPSPath(Path), reloadOnChange: false).GetSection(FathomConfiguration.Section),   // a snapshot: an object, not a following
            };
            WriteObject(FathomConfiguration.Bind(section));
        }
        catch (Exception unreadable) when (unreadable is FormatException or ArgumentException or InvalidDataException)
        {
            ThrowTerminatingError(new ErrorRecord(unreadable, "ConfigurationUnreadable", ErrorCategory.InvalidData, ParameterSetName == "Json" ? Json : Path));
        }
    }
}

/// <summary>
/// <b>The session's configuration — as written, or as in force with where each value came from.</b> Without a
/// switch, the configuration the context was made from and written to since, its secrets withheld (the context's
/// <c>Options</c>). With <c>-Effective</c>, every key in force with the source that supplied it — the file, the
/// environment, a key set in place, a default. With <c>-Target</c>, one target's settled words, each with the level
/// of the tree or the policy that settled it.
/// </summary>
/// <example>
///   <code>Get-FathomConfiguration -Target core-1</code>
/// </example>
[Cmdlet(VerbsCommon.Get, "FathomConfiguration", DefaultParameterSetName = "Configuration")]
[OutputType(typeof(FathomConfiguration), ParameterSetName = ["Configuration"])]
[OutputType(typeof(FathomEffectiveValue), ParameterSetName = ["Effective"])]
[OutputType(typeof(FathomEffectiveSetting), ParameterSetName = ["Target"])]
[OutputType(typeof(System.Collections.Specialized.OrderedDictionary), ParameterSetName = ["Hashtable"])]
public sealed class GetFathomConfigurationCommand : FathomCmdlet
{
    /// <summary>
    /// The configuration as an ordered hashtable — the shape <c>Set-FathomContext -Properties</c> takes and a person writes
    /// in the shell, so <c>ConvertTo-Json</c> and <c>ConvertFrom-Json -AsHashtable</c> carry it. Its secrets are <c>***</c>
    /// unless <c>-IncludeSecret</c>.
    /// </summary>
    [Parameter(Mandatory = true, ParameterSetName = "Hashtable")]
    public SwitchParameter AsHashtable { get; set; }

    /// <summary>With <c>-AsHashtable</c>, the credentials as they are, so the hashtable sets the same context again.</summary>
    [Parameter(ParameterSetName = "Hashtable")]
    public SwitchParameter IncludeSecret { get; set; }

    /// <summary>Every key in force, with the source that supplied it.</summary>
    [Parameter(Mandatory = true, ParameterSetName = "Effective")]
    [Parameter(ParameterSetName = "Target")]
    public SwitchParameter Effective { get; set; }

    /// <summary>One target's settled words, each with where it came from: a name in the context or its path.</summary>
    [Parameter(Mandatory = true, ParameterSetName = "Target")]
    [ArgumentCompleter(typeof(SnmpTargetCompleter))]
    public string Target { get; set; } = string.Empty;

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        FathomContext context = Session;
        switch (ParameterSetName)
        {
            case "Target":
                try
                {
                    WriteObject(context.GetEffectiveSettings(Target), enumerateCollection: true);
                }
                catch (KeyNotFoundException unknown)
                {
                    WriteError(new ErrorRecord(unknown, "TargetNotDeclared", ErrorCategory.ObjectNotFound, Target));
                }

                break;
            case "Effective":
                WriteObject(context.GetEffectiveConfiguration(), enumerateCollection: true);
                break;
            case "Hashtable":
                WriteObject(FathomConfigurationFiles.Ordered(IncludeSecret
                    ? FathomConfiguration.ToDictionary(context.Options)
                    : FathomConfiguration.ToRedactedDictionary(context.Options)));
                break;
            default:
                WriteObject(context.Options);
                break;
        }
    }
}

/// <summary>The formats .NET's configuration reads, as <c>Export-FathomConfiguration</c> writes them.</summary>
public enum FathomConfigurationFormat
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
/// Reading and writing the configuration as a file. Reading is the framework's own providers, one per format, with the
/// environment over the file as a host has it; writing is the inverse of each, so what is written reads back the same.
/// </summary>
internal static class FathomConfigurationFiles
{
    private static readonly System.Text.Json.JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>
    /// The configuration in a file, read the one way every face reads one (<see cref="FathomConfigurationFile.Read"/>): the
    /// file in any format, its environment's overlay, the environment's variables and the credentials directory, followed
    /// as they change. The root, so a context made from it names each key's source.
    /// </summary>
    /// <param name="path">The file, or the key-per-file directory.</param>
    /// <param name="reloadOnChange">Whether the files are followed as they are saved.</param>
    public static IConfigurationRoot Read(string path, bool reloadOnChange = true) => FathomConfigurationFile.Read(path, reloadOnChange);

    /// <summary>
    /// JSON text, read by the framework's JSON provider: the configuration's own shape, or a whole file's with its
    /// <c>Fathom</c> root, read as that section (<c>Fathom</c> is never a key of the configuration, so the two cannot be confused).
    /// </summary>
    /// <param name="json">The text.</param>
    /// <exception cref="FormatException">The text is not JSON.</exception>
    public static IConfiguration FromJson(string json)
    {
        IConfigurationRoot root = new ConfigurationBuilder().AddJsonStream(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json))).Build();
        return root.GetSection(FathomConfiguration.Section) is { } section && section.Exists() ? section : root;
    }

    /// <summary>The format a path's extension says; a path with none, or one no format has, is refused naming the formats.</summary>
    /// <param name="path">The file.</param>
    public static FathomConfigurationFormat FormatOf(string path) => System.IO.Path.GetExtension(path).ToUpperInvariant() switch
    {
        ".YAML" or ".YML" => FathomConfigurationFormat.Yaml,
        ".JSON" => FathomConfigurationFormat.Json,
        ".INI" => FathomConfigurationFormat.Ini,
        ".ENV" => FathomConfigurationFormat.Environment,
        _ => throw new ArgumentException(
            $"'{path}': the extension says no format; use .yaml, .yml, .json, .ini or .env, or say -Format (KeyPerFile for a directory)", nameof(path)),
    };

    /// <summary>Write the configuration in a format, redacted unless the caller asked for the secrets.</summary>
    /// <param name="configuration">The configuration.</param>
    /// <param name="path">The file, or for <see cref="FathomConfigurationFormat.KeyPerFile"/> the directory.</param>
    /// <param name="format">The format.</param>
    /// <param name="includeSecret">Whether the credentials are written as they are.</param>
    public static void Write(FathomConfiguration configuration, string path, FathomConfigurationFormat format, bool includeSecret)
    {
        IReadOnlyDictionary<string, object?> said = includeSecret
            ? FathomConfiguration.ToDictionary(configuration)
            : FathomConfiguration.ToRedactedDictionary(configuration);
        var whole = new Dictionary<string, object?> { [FathomConfiguration.Section] = said };
        switch (format)
        {
            case FathomConfigurationFormat.Yaml:
                WriteText(path, new YamlDotNet.Serialization.SerializerBuilder().WithQuotingNecessaryStrings().Build().Serialize(whole), includeSecret);
                break;
            case FathomConfigurationFormat.Json:
                WriteText(path, System.Text.Json.JsonSerializer.Serialize(whole, Indented), includeSecret);
                break;
            case FathomConfigurationFormat.Ini:
                WriteText(path, Ini(Keys(whole)), includeSecret);
                break;
            case FathomConfigurationFormat.Environment:
                WriteText(path, string.Concat(Keys(whole).Select(key => $"{string.Join("__", key.Path)}={OneLine(key)}{Environment.NewLine}")), includeSecret);
                break;
            case FathomConfigurationFormat.KeyPerFile:
                KeyPerFile(path, Keys(whole), includeSecret);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(format), format, "not a format the configuration is written in");
        }
    }

    /// <summary>The configuration's dictionary as the shell's own ordered hashtables and arrays.</summary>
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
            string parent = string.Join(':', key.Path[..^1]);
            if (parent != section)
            {
                if (section is not null) text.Append('\n');
                text.Append('[').Append(parent).Append("]\n");
                section = parent;
            }

            string value = OneLine(key);
            bool quoted = value.Length > 0 && (char.IsWhiteSpace(value[0]) || char.IsWhiteSpace(value[^1]) || (value.Length > 1 && value[0] == '"' && value[^1] == '"'));
            text.Append(key.Path[^1]).Append('=').Append(quoted ? $"\"{value}\"" : value).Append('\n');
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
                throw new ArgumentException($"{string.Join(':', key.Path)}: the key cannot be a file name; write this configuration as YAML, JSON or INI", nameof(keys));
            WriteText(System.IO.Path.Combine(directory, name), key.Value, secret);
        }
    }

    // A file holding credentials is its owner's alone on a system with modes (0600), however the umask is set and
    // whether or not the file was there before; one without credentials is written as any other file. On Windows a
    // file takes its folder's permissions, which in a user's profile are the user's.
    // Created with that mode, and an existing file narrowed before the credentials go in, so they never sit in a file
    // anyone else may read, even for the moment between writing and narrowing.
    private static void WriteText(string path, string text, bool secret)
    {
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.None };
        if (secret && !OperatingSystem.IsWindows())
        {
            const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            options.UnixCreateMode = OwnerOnly;
            if (File.Exists(path)) File.SetUnixFileMode(path, OwnerOnly);
        }

        using var writer = new StreamWriter(path, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false), options);
        writer.Write(text);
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

    private static SnmpVariableOptions Bound(IDictionary said)
    {
        var keys = new Hashtable(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry entry in said)
        {
            object? value = entry.Value is PSObject wrapped ? wrapped.BaseObject : entry.Value;
            keys[entry.Key.ToString()!] = value is string one && Lists.Contains(entry.Key.ToString(), StringComparer.OrdinalIgnoreCase) ? new object[] { one } : value;
        }

        var variable = new SnmpVariableOptions();
        try
        {
            FathomConfiguration.ToConfiguration(keys).Bind(variable, binder => binder.ErrorOnUnknownConfiguration = true);
        }
        catch (InvalidOperationException refused)
        {
            throw new ArgumentException($"the variable {{ {string.Join("; ", said.Keys.Cast<object>())} }} does not bind: {refused.Message}", refused);
        }

        if (variable.Objects.Count == 0) throw new ArgumentException("a variable names the objects it pulls: Objects = 'sysUpTime', 'ifTable'");
        variable.Name ??= variable.Objects[0];
        return variable;
    }
}
