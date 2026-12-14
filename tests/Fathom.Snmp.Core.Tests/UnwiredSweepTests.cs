// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Text.RegularExpressions;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>Things that are built and never connected, found by counting rather than by remembering.</b>
/// Dead wiring has surfaced in this project the same way every time — not from a review, but from someone
/// noticing months later that a thing was never actually hooked up. The September 2026 review
/// recorded sixteen such findings (its section G), every one discovered by hand.
/// <para>
/// A rule that is checked by remembering is not checked. Each fact below is mechanical: a declaration is
/// counted against its consumers, and the build fails when a declaration has none. They are deliberately
/// narrow — each one covers a seam where "declared" and "reachable" are separate acts, which is precisely
/// where this class of defect lives.
/// </para>
/// </summary>
public sealed partial class UnwiredSweepTests
{
    private static string Root => Repository.Root;

    private static IEnumerable<string> Sources(params string[] folders) =>
        from folder in folders
        let path = Path.Combine(Root, folder)
        where Directory.Exists(path)
        from file in Directory.EnumerateFiles(path, "*.cs", SearchOption.AllDirectories)
        where !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
           && !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
        select file;

    private static string AllText(params string[] folders) =>
        string.Join('\n', Sources(folders).Select(File.ReadAllText));

    [GeneratedRegex(@"\[Cmdlet\(Verbs\w+\.(\w+),\s*""(\w+)""")] private static partial Regex CmdletDeclaration();
    [GeneratedRegex(@"TryAddKeyedSingleton<([\w\.]+)>\(KeyedService\.AnyKey")] private static partial Regex KeyedAnyKey();
    [GeneratedRegex(@"\[MibModule\(""[^""]+""\)\]\s*public static partial class (\w+)")] private static partial Regex MibModuleType();
    [GeneratedRegex(@"static partial void (\w+)\(ILogger")] private static partial Regex LogMethod();

    /// <summary>
    /// <b>A cmdlet class the manifest does not export is a command nobody can run.</b> PowerShell discovers
    /// cmdlets by attribute, so the compiler cannot see the gap: the class builds, the verb-noun is right,
    /// and the command is simply absent from the module.
    /// </summary>
    [Fact]
    public void Every_cmdlet_class_is_exported_by_the_module_manifest()
    {
        string[] declared =
        [
            .. CmdletDeclaration().Matches(AllText("src/Fathom.Snmp.PowerShell"))
                .Select(m => $"{m.Groups[1].Value}-{m.Groups[2].Value}").Distinct().Order(StringComparer.Ordinal)
        ];
        Assert.NotEmpty(declared);

        string manifest = File.ReadAllText(Path.Combine(Root, "src", "Fathom.Snmp.PowerShell", "Fathom.Snmp.psd1"));

        string[] missing = [.. declared.Where(name => !manifest.Contains(name, StringComparison.Ordinal))];

        Assert.Empty(missing);
    }

    /// <summary>
    /// <b>A keyed registration nothing resolves is a service that is built on request and never requested.</b>
    /// `TryAddKeyedSingleton&lt;T&gt;(KeyedService.AnyKey, …)` compiles and registers whatever the key asks for,
    /// so an unused one is invisible — there is no unreferenced symbol for an analyser to see, because the
    /// registration *is* the reference.
    /// <para>
    /// A consumer is `[FromKeyedServices("…")] T`, `GetRequiredKeyedService&lt;T&gt;` or `GetKeyedService&lt;T&gt;`
    /// anywhere in the solution — production or test. Requiring only that *something* asks is deliberate: a
    /// keyed service exercised solely by a test is wired, just thinly.
    /// </para>
    /// </summary>
    [Fact]
    public void Every_keyed_service_registration_has_something_that_resolves_it()
    {
        string[] registered =
        [
            .. KeyedAnyKey().Matches(AllText("src"))
                .Select(m => m.Groups[1].Value.Split('.')[^1]).Distinct().Order(StringComparer.Ordinal)
        ];
        Assert.NotEmpty(registered);

        string consumers = AllText("src", "tests", "samples");

        string[] unresolved =
        [
            .. registered.Where(service => !Regex.IsMatch(consumers,
                $@"(FromKeyedServices\([^)]*\)\]\s*{Regex.Escape(service)}\b|GetRequiredKeyedService<{Regex.Escape(service)}>|GetKeyedService<{Regex.Escape(service)}>)"))
        ];

        Assert.Empty(unresolved);
    }

    /// <summary>
    /// <b>A generated MIB module nothing names is public API with no witness.</b> The generator turns a
    /// <c>.mib</c> file into dozens of members; nothing in the build says whether any of them was ever
    /// compiled against. A module used by a test or shown in a configuration has at least one witness that its
    /// shape is usable — one that never appears has none, and its first user is a stranger.
    /// </summary>
    [Fact]
    public void Every_generated_mib_module_is_used_by_a_test_or_a_configuration()
    {
        string[] modules =
        [
            .. MibModuleType().Matches(AllText("src")).Select(m => m.Groups[1].Value).Distinct().Order(StringComparer.Ordinal)
        ];
        Assert.NotEmpty(modules);

        // The witness corpus is deliberately NOT all of docs/. A defect register names every type it
        // reports on, so including one lets *writing a finding down* satisfy the rule — which is exactly what
        // happened the first time this test went green. A witness has to be a use of the module, not a
        // mention of it: the published documentation under docfx/, a sample, or a test.
        string witnesses = AllText("tests", "samples") + '\n' + string.Join('\n',
            new[] { "docfx" }
                .Select(d => Path.Combine(Root, d)).Where(Directory.Exists)
                .SelectMany(d => Directory.EnumerateFiles(d, "*.md", SearchOption.AllDirectories))
                .Select(File.ReadAllText));

        string[] unwitnessed = [.. modules.Where(module => !witnesses.Contains(module, StringComparison.Ordinal))];

        Assert.Empty(unwitnessed);
    }

    /// <summary>
    /// <b>A log method nothing calls is a diagnostic that can never appear.</b> Currently true and undefended:
    /// this holds it. The catalogue in <c>docs/EVENT-IDS.md</c> and the uniqueness rule in
    /// <c>DesignConformanceTests</c> both describe ids without asking whether any line is ever emitted.
    /// </summary>
    [Fact]
    public void Every_declared_log_method_is_called()
    {
        string source = AllText("src");
        string[] declared = [.. LogMethod().Matches(source).Select(m => m.Groups[1].Value).Distinct()];
        Assert.NotEmpty(declared);

        string[] uncalled =
        [
            .. declared.Where(name =>
                Regex.Count(source, $@"\b{Regex.Escape(name)}\s*\(")
                <= Regex.Count(source, $@"static partial void {Regex.Escape(name)}\s*\("))
        ];

        Assert.Empty(uncalled);
    }
    [GeneratedRegex(@"\[LoggerMessage\(EventId = (\d+)")] private static partial Regex EventIdDeclaration();

    /// <summary>
    /// <b>No event id is used twice anywhere in the SDK.</b> An id is the handle an operator filters and
    /// alerts on, so two unrelated events sharing one make every rule built on it wrong.
    /// </summary>
    /// <remarks>
    /// <c>DesignConformanceTests.Logger_message_event_ids_are_unique_across_the_assembly</c> already holds
    /// this — <em>per assembly</em>, by reflection over <c>typeof(FathomScope).Assembly</c>. That is why it
    /// stayed green while <c>Fathom.Snmp.Ldap</c> used <b>1501</b> and <b>1502</b>, already taken by
    /// <c>V3Log.InformUnacknowledged</c> and <c>NotificationLog.NotificationUndecodable</c> in
    /// <c>Fathom.Snmp.Core</c>: a collision between two assemblies is invisible to a rule scoped to one. This is
    /// section J's gating item in practice, and the reason the check is over source text: a grep reaches every
    /// project under `src/`, where reflection reaches only the ones `Fathom.Snmp.Core.Tests` references.
    /// </remarks>
    [Fact]
    public void No_event_id_is_used_twice_across_the_sdk()
    {
        var byId = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (string file in Sources("src"))
            foreach (Match match in EventIdDeclaration().Matches(File.ReadAllText(file)))
                (byId.TryGetValue(match.Groups[1].Value, out List<string>? where)
                    ? where
                    : byId[match.Groups[1].Value] = []).Add(Path.GetFileName(file));

        Assert.NotEmpty(byId);

        string[] collisions = [.. byId.Where(e => e.Value.Count > 1).Select(e => $"{e.Key}: {string.Join(", ", e.Value)}").Order(StringComparer.Ordinal)];

        Assert.Empty(collisions);
    }

}
