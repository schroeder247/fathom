// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>The configuration cookbook's files are configurations a host accepts, and its page shows each as it is.</b>
/// <c>samples/Configs</c> holds one file per everyday task, to copy and change. Each is read here as a host reads it — the
/// product's YAML provider, <c>AddFathom()</c> over the host's configuration, the packages that claim the <c>AgentX</c> and
/// <c>Store</c> sections, every validator — and then composed into its tree, so a key renamed in the code, a policy that does
/// not compile, a watch or a user named and not declared, fails the build rather than the reader's first start. Three
/// allowances, all the reader's machine rather than the file: a path the validator finds missing here (a MIB directory, a
/// capture), an interface address an environment's socket set binds and this host lacks, and a secret a file rightly leaves
/// out, which a credentials directory supplies at a real start and a stand-in supplies here.
/// <para>
/// <c>docfx/articles/configuration-cookbook.md</c> shows each file under <c>&lt;!-- sample: name.yaml --&gt;</c>, and each
/// recipe's PowerShell data file under <c>&lt;!-- sample: name.psd1 --&gt;</c>, its licence header left out, and the two may
/// not differ: <c>FATHOM_WRITE_SNIPPETS=1</c> writes the page's fences from the files. That a data file is the same
/// configuration as its YAML is <c>HashtableSampleTests</c>' to hold, in the module's tests, where the shell reads it.
/// </para>
/// </summary>
public sealed partial class SampleConfigurationTests
{
    private static string Folder => Path.Combine(Repository.Root, "samples", "Configs");

    private static string Page => Path.Combine(Repository.Root, "docfx", "articles", "configuration-cookbook.md");

    public static TheoryData<string> Samples() => [.. Files()];

    private static IEnumerable<string> Files()
        => Directory.EnumerateFiles(Folder, "*.yaml", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(Folder, path).Replace('\\', '/'))
            .Order(StringComparer.Ordinal);

    [Theory]
    [MemberData(nameof(Samples))]
    public async Task A_sample_is_a_configuration_a_host_accepts(string sample)
    {
        var services = new ServiceCollection();
        services.AddSingleton(WithStandInSecrets(Read(sample)));
        services.AddLogging();
        services.AddFathom();
        services.AddSnmpAgentX();
        services.AddFathomStore(_ => { });                  // the section's claim and its validator; no database is opened here
        await using ServiceProvider provider = services.BuildServiceProvider();

        var problems = new List<string>();
        bool missingPaths = false;
        Check(() => provider.GetRequiredService<IOptions<FathomConfiguration>>().Value, problems, ref missingPaths);
        Check(() => provider.GetRequiredService<IOptions<SnmpAgentXOptions>>().Value, problems, ref missingPaths);
        Check(() => provider.GetRequiredService<IOptions<FathomStoreOptions>>().Value, problems, ref missingPaths);
        Assert.True(problems.Count == 0, $"samples/Configs/{sample} is refused:\n  " + string.Join("\n  ", problems));
        if (missingPaths) return;                           // a path this machine lacks: the tree would refuse it the same way

        // The tree, composed: a user or a watch named and not declared, an object name the MIB does not know, are refused
        // here and nowhere earlier.
        // A watch's objects are resolved when its polls are built, after the tree: each, by the host's own MIB, here.
        SnmpMib mib = provider.GetRequiredService<SnmpMib>();
        string[] unknown = [.. provider.GetRequiredService<IOptions<FathomConfiguration>>().Value.Watches
            .SelectMany(watch => watch.Value.Objects.Select(name => (Watch: watch.Key, Name: name)))
            .Where(asked => !mib.TryResolve(asked.Name, out _))
            .Select(asked => $"Fathom:Watches:{asked.Watch}:Objects: '{asked.Name}' is a name the MIB does not know")];
        Assert.True(unknown.Length == 0, $"samples/Configs/{sample} is refused:\n  " + string.Join("\n  ", unknown));

        try { Assert.NotNull(provider.GetRequiredService<FathomEnvironments>().Targets); }
        catch (System.Net.Sockets.SocketException elsewhere) when (elsewhere.SocketErrorCode == System.Net.Sockets.SocketError.AddressNotAvailable)
        {
            // An environment's Exchange binds an interface of the reader's host (customers.yaml); this one has no such address.
        }
    }

    [Fact]
    public void The_cookbook_shows_every_sample_as_it_is()
    {
        string page = File.ReadAllText(Page).ReplaceLineEndings("\n");
        bool write = Environment.GetEnvironmentVariable("FATHOM_WRITE_SNIPPETS") == "1";
        var problems = new List<string>();

        // Each YAML, and each PowerShell data file beside one: the same recipe as a hashtable.
        foreach (string sample in Files().Concat(DataFiles()))
        {
            string language = sample.EndsWith(".psd1", StringComparison.Ordinal) ? "powershell" : "yaml";
            string shown = Shown(File.ReadAllText(Path.Combine(Folder, sample)).ReplaceLineEndings("\n"));
            Match fence = new Regex($"<!-- sample: {Regex.Escape(sample)} -->\\n```{language}\\n(?<yaml>(?:(?!```).*\\n)*?)```").Match(page);
            if (!fence.Success)
            {
                problems.Add($"{sample}: the cookbook does not show it (<!-- sample: {sample} --> and a {language} fence under it)");
                continue;
            }

            if (fence.Groups["yaml"].Value == shown) continue;
            if (write) page = page.Remove(fence.Groups["yaml"].Index, fence.Groups["yaml"].Length).Insert(fence.Groups["yaml"].Index, shown);
            else problems.Add($"{sample}: the cookbook's copy differs from the file; FATHOM_WRITE_SNIPPETS=1 writes it");
        }

        foreach (Match marker in Marker().Matches(page))
        {
            if (!File.Exists(Path.Combine(Folder, marker.Groups["name"].Value)))
                problems.Add($"the cookbook shows samples/Configs/{marker.Groups["name"].Value}, which is not there");
        }

        if (write) File.WriteAllText(Page, page);
        Assert.True(problems.Count == 0, "the cookbook and its files disagree:\n  " + string.Join("\n  ", problems));
    }

    private static IEnumerable<string> DataFiles()
        => Directory.EnumerateFiles(Folder, "*.psd1", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(Folder, path).Replace('\\', '/'))
            .Order(StringComparer.Ordinal);

    // A sample as the page shows it: without the licence header every file in the repository opens with.
    private static string Shown(string text)
    {
        string[] lines = text.Split('\n');
        int skip = 0;
        while (skip < lines.Length && (lines[skip].StartsWith("# This Source Code Form", StringComparison.Ordinal) || lines[skip].StartsWith("# License, v. 2.0", StringComparison.Ordinal))) skip++;
        if (skip > 0 && skip < lines.Length && lines[skip] == "#") skip++;
        return string.Join('\n', lines.Skip(skip));
    }

    // The file as a host reads it; an overlay (fathom.Staging.yaml) over the file it overlays, as AddFathomConfiguration
    // lays the environment's file over the base one.
    private static IConfigurationRoot Read(string sample)
    {
        string path = Path.Combine(Folder, sample);
        var builder = new ConfigurationBuilder().SetBasePath(Path.GetDirectoryName(path)!);
        if (OverlayName().Match(Path.GetFileName(path)) is { Success: true } overlay
            && File.Exists(Path.Combine(Path.GetDirectoryName(path)!, overlay.Groups["base"].Value + ".yaml")))
            builder.AddYamlFile(overlay.Groups["base"].Value + ".yaml");
        builder.AddYamlFile(Path.GetFileName(path));
        return builder.Build();
    }

    private static void Check(Func<object> bind, List<string> problems, ref bool missingPaths)
    {
        try { _ = bind(); }
        catch (Exception refused) when (refused is OptionsValidationException or InvalidOperationException)
        {
            IEnumerable<string> lines = refused is OptionsValidationException validation
                ? validation.Failures.SelectMany(failure => failure.Split('\n'))
                : refused.Message.Split('\n');
            foreach (string line in lines.Select(line => line.Trim().TrimStart('•').Trim()).Where(line => line.Length > 0 && !line.EndsWith("is not usable:", StringComparison.Ordinal)))
            {
                if (line.Contains("does not exist", StringComparison.Ordinal)) missingPaths = true;   // the reader's machine has it; this one does not
                else problems.Add(line);
            }
        }
    }

    // A user whose passphrase the file leaves to a credentials directory has a stand-in here, as that directory would
    // supply one at a real start; nothing else is added.
    private static IConfiguration WithStandInSecrets(IConfigurationRoot root)
    {
        var standIns = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (IConfigurationSection user in root.GetSection("Fathom:Security:Users").GetChildren())
        {
            if (Protocol(user["Auth"]) && user["AuthPassword"] is null && user["AuthKey"] is null) standIns[$"{user.Path}:AuthPassword"] = "stand-in-auth-passphrase";
            if (Protocol(user["Priv"]) && user["PrivPassword"] is null && user["PrivKey"] is null) standIns[$"{user.Path}:PrivPassword"] = "stand-in-priv-passphrase";
        }

        return new ConfigurationBuilder().AddConfiguration(root).AddInMemoryCollection(standIns).Build();

        static bool Protocol(string? said) => !string.IsNullOrEmpty(said) && !said.Equals("None", StringComparison.OrdinalIgnoreCase);
    }

    [GeneratedRegex(@"^(?<base>[^.]+)\.(?<environment>[A-Z][A-Za-z]+)\.yaml$")]
    private static partial Regex OverlayName();

    [GeneratedRegex(@"<!-- sample: (?<name>[A-Za-z0-9./-]+\.(?:yaml|psd1)) -->")]
    private static partial Regex Marker();
}
