// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyModel;
using NuGet.Configuration;
using NuGet.Packaging;
using NuGet.Packaging.Core;
using NuGet.Packaging.Licenses;
using NuGet.Versioning;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>The notices name everything the release ships that is not Fathom's, and every installer's licence field says what
/// it installs.</b> The third-party work is read where the build says it is, never listed by hand: each shipped folder's
/// <c>*.deps.json</c> (<see cref="DependencyContextJsonReader"/>) names its packages, and each package's <c>.nuspec</c>
/// (<see cref="NuspecReader"/>, in the NuGet global packages folder) gives its licence expression and copyright, and the
/// package's own notice files are reproduced word for word. From that, <c>THIRD-PARTY-NOTICES.md</c> below its marker and
/// the Debian copyright file (<c>installer/linux/copyright</c>, DEP-5) are rendered, and each installer's licence field and
/// each NuGet package's licence expression is held to the SPDX expression of what it installs or holds.
/// </summary>
/// <remarks>
/// <c>FATHOM_WRITE_NOTICES=1</c> renders both files, as the other derived files are re-rendered; a licence with no text in
/// <c>LICENSES</c> (the REUSE folder) fails the render, naming it. The .NET runtime is the one component the gate cannot read: the
/// command line carries it only once <c>tools/release.ps1</c> publishes it self-contained, so its licence and copyright are
/// the ones its runtime pack states (MIT; its <c>LICENSE.TXT</c> and its <c>.nuspec</c>), its notice is the one the packages
/// built with it carry, and the release script checks the runtime pack's own notice against this file before anything
/// ships.
/// </remarks>
public sealed partial class ThirdPartyNoticesTests
{
    private const string NoticesFile = "THIRD-PARTY-NOTICES.md";

    private const string CopyrightFile = "installer/linux/copyright";

    private const string Marker = "<!-- Everything below is rendered by ThirdPartyNoticesTests from what the release ships (FATHOM_WRITE_NOTICES=1): change the test or LICENSES, not the text. -->";

    // Fathom's own copyright holders, as LICENSE's header names them.
    private const string FathomCopyright = "2026 Fathom contributors";

    // The licences of the MIB text in the corpus, as THIRD-PARTY-NOTICES.md's own section gives them: the IETF Trust's
    // grant, and net-snmp's COPYING as Fedora's net-snmp package writes it.
    private static readonly string[] MibLicences = ["BSD-3-Clause", "MIT-CMU", "MIT"];

    // The licences every Debian system holds in /usr/share/common-licenses, which a copyright file refers to rather than
    // repeating (Debian Policy 12.5); lintian asks it of the Apache licence.
    private static readonly string[] CommonLicences = ["Apache-2.0", "MPL-2.0"];

    // The folders of third-party code a release ships: the command line, published self-contained (tools/release.ps1), so
    // its folder -- /usr/lib/fathom-snmp in every Linux package -- holds the .NET runtime too; and the module, published
    // with every assembly it needs beside it. Each is read from the build output that says what it holds.
    private static readonly Part[] Parts =
    [
        new("command line", "Fathom.Snmp.Cli", "fathom", "usr/lib/fathom-snmp"),
        new("module", "Fathom.Snmp.PowerShell", "Fathom.Snmp.PowerShell", RuntimeFolder: null),
    ];

    [Fact]
    public void The_notices_are_rendered_from_what_the_release_ships()
    {
        Shipment shipment = Shipment.Read();
        string notices = Read(NoticesFile);
        int marker = notices.IndexOf(Marker, StringComparison.Ordinal);
        Assert.True(marker >= 0, $"{NoticesFile} has lost its marker; the text above it is written by hand, the rest rendered:\n  {Marker}");
        string written = notices[..(marker + Marker.Length)] + "\n";
        // The file's own SPDX tag (REUSE) names Fathom's licence and every licence whose text it reproduces, which
        // tools/package-linux.ps1 reads to choose the texts an Arch package carries.
        // REUSE-IgnoreStart
        string tag = "SPDX-License-Identifier: " + Expression(shipment.Licences(part: null));
        // REUSE-IgnoreEnd
        Assert.True(written.Contains("\n" + tag + "\n", StringComparison.Ordinal), $"{NoticesFile}'s header has lost its SPDX tag, or names other licences than it reproduces; it should read:\n  {tag}");

        (string Path, string Text)[] rendered =
        [
            (NoticesFile, written + RenderNotices(shipment)),
            (CopyrightFile, RenderCopyright(shipment, MibSection(written))),
        ];

        bool write = Environment.GetEnvironmentVariable("FATHOM_WRITE_NOTICES") == "1";
        var drifted = new List<string>();
        foreach ((string path, string text) in rendered)
        {
            if (write) File.WriteAllText(Path.Combine(Repository.Root, path), text);
            if (Read(path) != text) drifted.Add(path);
        }

        Assert.True(drifted.Count == 0, "notices that no longer say what the release ships; re-render with FATHOM_WRITE_NOTICES=1 and review the diff:\n  " + string.Join("\n  ", drifted));
    }

    [Fact]
    public void Every_installer_declares_the_licences_of_what_it_installs()
    {
        Shipment shipment = Shipment.Read();
        string[] commandLine = shipment.Licences("command line");
        string[] module = shipment.Licences("module");
        string[] everything = shipment.Licences(part: null);

        (string File, Regex Field, string Expected)[] fields =
        [
            ("installer/linux/fathom-snmp.yaml", YamlLicence(), Expression(commandLine)),
            ("installer/linux/fathom-snmp-powershell.yaml", YamlLicence(), Expression(module)),
            ("installer/linux/fathom-snmp-sdk.yaml", YamlLicence(), Expression(MibLicences)),
            ("installer/linux/PKGBUILD.in", ArchLicence(), Expression(commandLine)),
            ("installer/homebrew/fathom-snmp.rb.in", HomebrewLicence(), "all_of: [" + string.Join(", ", Identifiers(commandLine).Select(id => $"\"{id}\"")) + "]"),
            ("installer/scoop/fathom-snmp.json.in", ScoopLicence(), string.Join(',', Identifiers(commandLine))),
            // The MSI winget installs holds the command line, the module and the SDK's packages.
            ("installer/winget/FathomSnmp.Fathom.locale.en-US.yaml.in", WingetLicence(), Expression(everything)),
            ("tools/package-container.ps1", ContainerLicence(), Expression(commandLine)),
        ];

        string[] wrong =
        [
            .. fields.Select(field => (field.File, Found: field.Field.Match(Read(field.File)), field.Expected))
                .Where(field => !field.Found.Success || field.Found.Groups["value"].Value != field.Expected)
                .Select(field => field.Found.Success
                    ? $"{field.File} says {field.Found.Groups["value"].Value}; what it installs is {field.Expected}"
                    : $"{field.File} has no licence field where this test reads one; what it installs is {field.Expected}"),
        ];

        Assert.True(wrong.Length == 0, "installers whose licence is not what they install:\n  " + string.Join("\n  ", wrong));
    }

    [Fact]
    public async Task Every_package_declares_the_licences_of_what_it_holds()
    {
        Shipment shipment = Shipment.Read();
        string configuration = typeof(ThirdPartyNoticesTests).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()!.Configuration;
        string[] projects = [.. Directory.EnumerateFiles(Path.Combine(Repository.Root, "src"), "*.csproj", SearchOption.AllDirectories).Order(StringComparer.Ordinal)];

        IReadOnlyDictionary<string, string>[] evaluated = await Task.WhenAll(projects.Select(project => EvaluateAsync(project, configuration)));

        // A library holds Fathom's code, and the MIB text if its assembly embeds the corpus; a tool holds its project's
        // whole closure but the runtime, which is the machine's.
        IReadOnlyDictionary<string, string>[] packages = [.. evaluated.Where(project => project["IsPackable"] == "true")];
        string[] wrong =
        [
            .. packages.Select(package => (Id: package["PackageId"], Declared: package["PackageLicenseExpression"], Holds: package["PackAsTool"] == "true"
                    ? Expression(shipment.Licences(Parts.Single(part => part.Application == Path.GetFileNameWithoutExtension(package["TargetPath"])).Name, runtime: false))
                    : Expression(Shipment.EmbedsCorpus(package["TargetPath"]) ? MibLicences : [])))
                .Where(package => package.Declared != package.Holds)
                .Select(package => $"{package.Id} declares '{package.Declared}'; what it holds is {package.Holds}"),
        ];

        Assert.Contains(packages, package => package["PackAsTool"] == "true");
        Assert.True(wrong.Length == 0, "packages whose licence expression is not what they hold:\n  " + string.Join("\n  ", wrong));
    }

    // ---- What ships -------------------------------------------------------------------------------------------------------

    // A folder of third-party code a release ships: the project that builds it, the name of its deps file, and, when it
    // carries the .NET runtime, the folder a Linux package installs it in -- all of which but Fathom's own files is the
    // runtime's.
    private sealed record Part(string Name, string Project, string Application, string? RuntimeFolder)
    {
        public bool CarriesRuntime => RuntimeFolder is not null;
    }

    private sealed record Notice(string File, string Text);

    // One third-party component: a package, or the .NET runtime. Files are the names it puts in a folder.
    private sealed record Component(string Name, string Version, string Licence, string Copyright, string Source, string[] Files, Notice[] Notices, string[] Parts);

    private sealed record Shipment(Component Runtime, Component[] Packages, string[] CorpusAssemblies, string[] OwnFiles, string RuntimeFolder)
    {
        // The runtime first, then the packages by name: the order every list of them is in.
        public Component[] Components => [Runtime, .. Packages];

        // The licences of the third-party work in one part, or in every part, with the MIB text's; without the runtime's
        // for what runs on the machine's own .NET.
        public string[] Licences(string? part, bool runtime = true)
            => [.. MibLicences, .. Components.Where(component => (runtime || !ReferenceEquals(component, Runtime)) && (part is null || component.Parts.Contains(part))).Select(component => component.Licence)];

        public static Shipment Read()
        {
            Assembly test = typeof(ThirdPartyNoticesTests).Assembly;
            string configuration = test.GetCustomAttribute<AssemblyConfigurationAttribute>()!.Configuration;
            // What ships is built for the LTS alone, whichever framework this test runs on.
            string framework = Lts;
            var packages = new VersionFolderPathResolver(SettingsUtility.GetGlobalPackagesFolder(Settings.LoadDefaultSettings(Repository.Root)));

            var found = new List<(string Part, Component Component)>();
            var corpus = new SortedSet<string>(StringComparer.Ordinal);
            var own = new SortedSet<string>(StringComparer.Ordinal);
            foreach (Part part in Parts)
            {
                // The project's own build output: the test project references it, so it is built first and current.
                string output = Path.Combine(Repository.Root, "src", part.Project, "bin", configuration, framework);
                string deps = Path.Combine(output, part.Application + ".deps.json");
                Assert.True(File.Exists(deps), $"{deps} is missing: build {part.Project} in {configuration} first");
                DependencyContext context;
                using (FileStream stream = File.OpenRead(deps))
                using (var reader = new DependencyContextJsonReader())
                    context = reader.Read(stream);

                if (part.CarriesRuntime) own.UnionWith([part.Application + ".deps.json", part.Application + ".runtimeconfig.json"]);
                foreach (RuntimeLibrary library in context.RuntimeLibraries)
                {
                    string[] assets = [.. library.RuntimeAssemblyGroups.SelectMany(group => group.AssetPaths)
                        .Concat(library.NativeLibraryGroups.SelectMany(group => group.AssetPaths))
                        .Concat(library.ResourceAssemblies.Select(resource => resource.Path))];
                    string[] files = [.. assets.Select(asset => Path.GetFileName(asset)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
                    switch (library.Type)
                    {
                        case "project":
                            corpus.UnionWith(assets.Where(asset => EmbedsCorpus(Path.Combine(output, asset))).Select(asset => Path.GetFileName(asset)));
                            if (part.CarriesRuntime) own.UnionWith(files);
                            break;
                        // A package that puts no file in the folder -- a reference the host supplies, a metapackage -- ships
                        // nothing of its own.
                        case "package" when files.Length > 0:
                            found.Add((part.Name, Package(packages, library, files)));
                            break;
                        case "package":
                            break;
                        default:
                            Assert.Fail($"{deps} lists {library.Name} as a '{library.Type}' library, which this test cannot say the licence of");
                            break;
                    }
                }
            }

            // The runtime's notice is the one the packages built with it carry, which says whose it is in its first line.
            Notice? runtimeNotice = found.SelectMany(entry => entry.Component.Notices).FirstOrDefault(notice => notice.Text.StartsWith(".NET Runtime uses third-party libraries", StringComparison.Ordinal));
            Assert.True(runtimeNotice is not null, "no shipped package carries the .NET runtime's THIRD-PARTY-NOTICES.TXT, which the runtime's entry reproduces");
            Part runtimePart = Parts.Single(part => part.CarriesRuntime);
            var runtime = new Component(".NET runtime (Microsoft.NETCore.App)", framework.Replace("net", string.Empty, StringComparison.Ordinal) + ".x", "MIT",
                "Copyright (c) .NET Foundation and Contributors; © Microsoft Corporation. All rights reserved.", "https://github.com/dotnet/runtime", Files: [], Notices: [runtimeNotice], Parts: [runtimePart.Name]);

            Component[] packaged =
            [
                .. found.GroupBy(entry => (entry.Component.Name, entry.Component.Version))
                    .Select(group => group.First().Component with { Parts = [.. Parts.Select(part => part.Name).Where(name => group.Any(entry => entry.Part == name))] })
                    .OrderBy(component => component.Name, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(component => NuGetVersion.Parse(component.Version)),
            ];
            return new Shipment(runtime, packaged, [.. corpus], [.. own], runtimePart.RuntimeFolder!);
        }

        private static Component Package(VersionFolderPathResolver packages, RuntimeLibrary library, string[] files)
        {
            NuGetVersion version = NuGetVersion.Parse(library.Version);
            var nuspec = new NuspecReader(packages.GetManifestFilePath(library.Name, version));
            LicenseMetadata? licence = nuspec.GetLicenseMetadata();
            Assert.True(licence is { Type: LicenseType.Expression }, $"{library.Name} {library.Version} states its licence as a file or a URL, not an SPDX expression: read it, and teach this test what it is");
            Assert.True(licence.LicenseExpression is NuGetLicense, $"{library.Name} {library.Version} is under '{licence.License}': teach the installers' fields a compound licence");

            Notice[] notices =
            [
                .. Directory.EnumerateFiles(packages.GetInstallPath(library.Name, version))
                    .Where(file => Path.GetFileName(file).Contains("notice", StringComparison.OrdinalIgnoreCase))
                    .Order(StringComparer.Ordinal)
                    // Word for word but for line endings and what trails the text: RichEdit ends its files with a NUL.
                    .Select(file => new Notice(Path.GetFileName(file), File.ReadAllText(file).ReplaceLineEndings("\n").TrimEnd().TrimEnd('\0').TrimEnd())),
            ];
            RepositoryMetadata repository = nuspec.GetRepositoryMetadata();
            string source = repository.Url is { Length: > 0 } url
                ? GitSuffix().Replace(url.TrimEnd('/'), string.Empty) + (repository.Commit is { Length: > 0 } commit ? "/tree/" + commit : string.Empty)
                : nuspec.GetProjectUrl() ?? string.Empty;
            string copyright = nuspec.GetCopyright() is { Length: > 0 } stated ? stated : $"its authors, {nuspec.GetAuthors()} (the package states no copyright)";
            return new Component(nuspec.GetId(), version.ToNormalizedString(), licence.License, copyright, source, files, notices, Parts: []);
        }

        // Whether a Fathom assembly embeds the built-in corpus, whose MIB text is under the modules' own licences.
        public static bool EmbedsCorpus(string assembly)
        {
            using FileStream stream = File.OpenRead(assembly);
            using var pe = new PEReader(stream);
            MetadataReader metadata = pe.GetMetadataReader();
            return metadata.ManifestResources.Any(handle => metadata.GetString(metadata.GetManifestResource(handle).Name).EndsWith("mib-index.tsv", StringComparison.Ordinal));
        }
    }

    // ---- THIRD-PARTY-NOTICES.md ---------------------------------------------------------------------------------------------

    private static string RenderNotices(Shipment shipment)
    {
        var text = new StringBuilder();
        text.Append("""

            ## Libraries and the .NET runtime

            Each package the command line's and the module's `*.deps.json` list, with the licence its `.nuspec` declares (an SPDX
            expression) and the copyright notice it states, which is the "above copyright notice" its licence speaks of. The
            licences' texts are under [Licence texts](#licence-texts), and a notice file a component carries is reproduced under
            [Notices the components carry](#notices-the-components-carry), word for word.

            | Component | Version | Licence | Copyright | Source | Command line | Module |
            | --- | --- | --- | --- | --- | :-: | :-: |

            """);
        foreach (Component component in shipment.Components)
        {
            string Mark(string part) => component.Parts.Contains(part) ? "✓" : string.Empty;
            text.Append("| ").AppendJoin(" | ", [component.Name, component.Version, component.Licence, Cell(component.Copyright), SourceLink(component.Source), Mark("command line"), Mark("module")]).Append(" |\n");
        }

        text.Append("\n## Licence texts\n");
        foreach (string licence in shipment.Components.Select(component => component.Licence).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            text.Append("\n### ").Append(licence).Append("\n\n")
                .Append("The licence of every component the table above marks ").Append(licence).Append(", each under the copyright notice the table gives it.\n\n")
                .Append(Fenced(LicenceText(licence), "text"));
        }

        text.Append("\n## Notices the components carry\n");
        foreach ((Notice notice, Component[] carriers) in Carried(shipment))
        {
            text.Append("\n### ").Append(carriers[0].Name).Append(": `").Append(notice.File).Append("`\n\n")
                .Append("Carried by ").Append(Names(carriers)).Append(".\n\n")
                .Append(Fenced(notice.Text, Path.GetExtension(notice.File).Equals(".rtf", StringComparison.OrdinalIgnoreCase) ? "rtf" : "text"));
        }

        return text.ToString();
    }

    // Each distinct notice, once, with the components that carry it, in the table's order.
    private static (Notice Notice, Component[] Carriers)[] Carried(Shipment shipment)
        => [.. shipment.Components.SelectMany(component => component.Notices.Select(notice => (notice, component)))
            .GroupBy(entry => entry.notice.Text, StringComparer.Ordinal)
            .Select(group => (group.First().notice, Carriers: group.Select(entry => entry.component).Distinct().ToArray()))];

    private static string Names(IEnumerable<Component> components)
    {
        string[] names = [.. components.Select(component => component.Name).Distinct(StringComparer.Ordinal)];
        return names.Length == 1 ? names[0] : string.Join(", ", names[..^1]) + " and " + names[^1];
    }

    private static string Cell(string text) => text.Replace("|", "\\|", StringComparison.Ordinal);

    private static string SourceLink(string url)
    {
        Match github = GitHub().Match(url);
        if (!github.Success) return url.Length == 0 ? string.Empty : $"<{url}>";
        string commit = github.Groups["commit"].Value;
        return $"[{github.Groups["repository"].Value}{(commit.Length == 0 ? string.Empty : "@" + commit[..Math.Min(8, commit.Length)])}]({url})";
    }

    // A fence longer than any run of backticks in the text, so a notice that quotes one cannot close it.
    private static string Fenced(string body, string language)
    {
        string fence = new('`', Math.Max(3, Backticks().Matches(body).Select(match => match.Length + 1).DefaultIfEmpty(0).Max()));
        return $"{fence}{language}\n{body}\n{fence}\n";
    }

    private static string LicenceText(string licence)
    {
        string path = Path.Combine(Repository.Root, "LICENSES", licence + ".txt");
        Assert.True(File.Exists(path), $"a shipped component is under {licence}, which has no text in LICENSES: add {licence}.txt (see CONTRIBUTING.md)");
        return File.ReadAllText(path).ReplaceLineEndings("\n").Trim('\n');
    }

    // ---- installer/linux/copyright (DEP-5) ----------------------------------------------------------------------------------

    // The section of THIRD-PARTY-NOTICES.md written by hand about the corpus's MIB text, which the copyright file quotes.
    private static string MibSection(string written)
    {
        int start = written.IndexOf("\n## MIB text\n", StringComparison.Ordinal);
        Assert.True(start >= 0, $"{NoticesFile} has no '## MIB text' section above its marker, which the copyright file quotes");
        return written[(start + 1)..written.IndexOf(Marker, StringComparison.Ordinal)].TrimEnd();
    }

    // One file for fathom-snmp, fathom-snmp-powershell and fathom-snmp-sdk: a paragraph names files by where any of them
    // installs one, and the last paragraph that matches a file is its licence (DEP-5, "Files").
    private static string RenderCopyright(Shipment shipment, string mibSection)
    {
        var text = new StringBuilder();
        Paragraph(text,
            ("Format", "https://www.debian.org/doc/packaging-manuals/copyright-format/1.0/"),
            ("Upstream-Name", "Fathom SNMP"),
            ("Upstream-Contact", "https://github.com/schroeder247/fathom/issues"),
            ("Source", "https://github.com/schroeder247/fathom"),
            ("Comment", """
                The copyright and licence of every file in fathom-snmp, fathom-snmp-powershell and
                fathom-snmp-sdk, which share this file: a paragraph whose files a package does not
                hold says nothing of that package. Rendered from what the release ships by
                ThirdPartyNoticesTests, as THIRD-PARTY-NOTICES.md is; do not edit it by hand.
                """));
        Paragraph(text, ("Files", "*"), ("Copyright", FathomCopyright), ("License", "MPL-2.0"));

        Component runtime = shipment.Runtime;
        var placed = new Dictionary<string, string>(StringComparer.Ordinal);
        Paragraph(text,
            ("Files", shipment.RuntimeFolder + "/*"),
            ("Copyright", runtime.Copyright),
            ("License", runtime.Licence),
            ("Comment", $"The {runtime.Name} {runtime.Version}, which the command line carries: it is\nself-contained, so it needs no .NET on the machine.\n\n" + NoticeComment(runtime.Notices, shipment.RuntimeFolder + "/*", placed)));
        Paragraph(text,
            ("Files", string.Join('\n', shipment.OwnFiles.Select(file => $"{shipment.RuntimeFolder}/{file}"))),
            ("Copyright", FathomCopyright),
            ("License", "MPL-2.0"),
            ("Comment", "The command line's own files, beside the runtime in its folder."));
        Paragraph(text,
            ("Files", string.Join('\n', shipment.CorpusAssemblies.SelectMany(assembly => new[] { "*/" + assembly, $"*/{Path.GetFileNameWithoutExtension(assembly)}.*.nupkg" }))),
            ("Copyright", $"{FathomCopyright}\nthe authors of the MIB modules quoted below, as each one states"),
            ("License", "MPL-2.0 and " + string.Join(" and ", MibLicences.Distinct())),
            ("Comment", "These assemblies, and the SDK's packages of them, embed the built-in MIB corpus, whose\nDESCRIPTION text is the MIB modules' own:\n\n" + mibSection));

        foreach (IGrouping<(string Licence, string Copyright, string Notices), Component> group in shipment.Packages
            .GroupBy(component => (component.Licence, component.Copyright, string.Join('\n', component.Notices.Select(notice => notice.Text))))
            .OrderBy(group => group.First().Name, StringComparer.OrdinalIgnoreCase))
        {
            string files = string.Join('\n', group.SelectMany(component => component.Files).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(file => "*/" + file));
            string components = string.Join('\n', group.Select(component => $"{component.Name} {component.Version}" + (component.Source.Length == 0 ? string.Empty : ", " + component.Source)));
            string notices = group.First().Notices.Length == 0 ? string.Empty : "\n\n" + NoticeComment(group.First().Notices, files.Split('\n')[0], placed);
            Paragraph(text, ("Files", files), ("Copyright", group.Key.Copyright), ("License", group.Key.Licence), ("Comment", components + notices));
        }

        foreach (string licence in shipment.Licences(part: null).Append("MPL-2.0").Distinct().Order(StringComparer.Ordinal))
        {
            string body = CommonLicences.Contains(licence)
                ? $"On Debian systems, the complete text of this licence is in\n/usr/share/common-licenses/{licence}."
                : LicenceText(licence);
            Paragraph(text, ("License", licence + "\n" + body));
        }

        return text.ToString().TrimEnd('\n') + "\n";
    }

    // A notice, the first time a paragraph needs it; after that, where it is.
    private static string NoticeComment(Notice[] notices, string files, Dictionary<string, string> placed)
        => string.Join("\n\n", notices.Select(notice =>
        {
            if (placed.TryGetValue(notice.Text, out string? where)) return $"The notice they carry, {notice.File}, is the one in the paragraph for {where}.";
            placed.Add(notice.Text, files);
            return $"The notice carried with these files, {notice.File}, word for word:\n\n{notice.Text}";
        }));

    // A DEP-5 paragraph: a field's first line follows its name, and every further line is indented by one space, an empty
    // one written as a lone full stop.
    private static void Paragraph(StringBuilder text, params (string Field, string Value)[] fields)
    {
        foreach ((string field, string value) in fields)
        {
            string[] lines = value.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
            text.Append(field).Append(':');
            if (lines[0].Length > 0) text.Append(' ').Append(lines[0]);
            text.Append('\n');
            foreach (string line in lines.Skip(1)) text.Append(' ').Append(line.Length == 0 ? "." : line).Append('\n');
        }

        text.Append('\n');
    }

    // ---- Licence fields -----------------------------------------------------------------------------------------------------

    // Fathom's own licence first, then every other one its parts are under, as one SPDX expression.
    private static string Expression(IEnumerable<string> licences) => string.Join(" AND ", Identifiers(licences));

    private static string[] Identifiers(IEnumerable<string> licences)
        => ["MPL-2.0", .. licences.Where(licence => licence != "MPL-2.0").Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    private static string Read(string path) => File.ReadAllText(Path.Combine(Repository.Root, path)).ReplaceLineEndings("\n");

    // A project as MSBuild evaluates it, in the test's own configuration and with the switch that makes the CLI its .NET
    // tool: `dotnet msbuild -getProperty`, the way tools/release.ps1 reads the version.
    // The LTS the command line and the module ship on (Directory.Build.props' FathomLts, stamped into this assembly).
    private static string Lts => typeof(ThirdPartyNoticesTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(metadata => metadata.Key == "FathomLts").Value!;

    private static async Task<IReadOnlyDictionary<string, string>> EvaluateAsync(string project, string configuration)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host ? host : "dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Repository.Root,
        };
        // One framework, the LTS's: a project that targets two has no TargetPath until one is chosen.
        foreach (string argument in (string[])["msbuild", project, $"-p:Configuration={configuration}", $"-p:TargetFramework={Lts}", "-p:FathomTool=true",
            "-getProperty:IsPackable", "-getProperty:PackAsTool", "-getProperty:PackageId", "-getProperty:PackageLicenseExpression", "-getProperty:TargetPath"])
            start.ArgumentList.Add(argument);

        using Process process = Process.Start(start)!;
        Task<string> error = process.StandardError.ReadToEndAsync();
        string output = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, $"dotnet msbuild {project} -getProperty failed:\n{await error}{output}");
        using JsonDocument document = JsonDocument.Parse(output);
        return document.RootElement.GetProperty("Properties").EnumerateObject().ToDictionary(property => property.Name, property => property.Value.GetString() ?? string.Empty, StringComparer.Ordinal);
    }

    [GeneratedRegex(@"^license: (?<value>.+)$", RegexOptions.Multiline)]
    private static partial Regex YamlLicence();

    [GeneratedRegex(@"^license=\('(?<value>[^']+)'\)$", RegexOptions.Multiline)]
    private static partial Regex ArchLicence();

    [GeneratedRegex(@"^\s+license (?<value>.+)$", RegexOptions.Multiline)]
    private static partial Regex HomebrewLicence();

    [GeneratedRegex(@"^\s+""license"": ""(?<value>[^""]+)"",$", RegexOptions.Multiline)]
    private static partial Regex ScoopLicence();

    [GeneratedRegex(@"^License: (?<value>.+)$", RegexOptions.Multiline)]
    private static partial Regex WingetLicence();

    [GeneratedRegex(@"'org\.opencontainers\.image\.licenses=(?<value>[^']+)'")]
    private static partial Regex ContainerLicence();

    [GeneratedRegex(@"^https://github\.com/(?<repository>[^/]+/[^/]+?)(?:/tree/(?<commit>[0-9a-f]+))?/?$")]
    private static partial Regex GitHub();

    [GeneratedRegex(@"\.git$")]
    private static partial Regex GitSuffix();

    [GeneratedRegex("`+")]
    private static partial Regex Backticks();
}
