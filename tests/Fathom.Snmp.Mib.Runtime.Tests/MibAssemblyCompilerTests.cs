// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Security.Cryptography;
using Fathom.Mib.Generator;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Oid = Fathom.Snmp.Oid;

namespace Fathom.Mib.Runtime.Tests;

/// <summary>
/// <b>MIB text compiled into signed assemblies, cached, and loaded as types.</b> Each test writes its own MIB file,
/// so each has its own cache entry (an entry is named by its source's path); the caches themselves are under the
/// process's temporary <see cref="TestFolder.MibsHome"/>.
/// </summary>
[Collection(MibCaches.Collection)]
public sealed class MibAssemblyCompilerTests
{
    private const string AcmeMib = """
        ACME-MIB DEFINITIONS ::= BEGIN

        IMPORTS
            MODULE-IDENTITY, OBJECT-TYPE, Counter32, Integer32
                FROM SNMPv2-SMI
            DisplayString
                FROM SNMPv2-TC;

        acmeMIB MODULE-IDENTITY
            LAST-UPDATED "202601010000Z"
            ORGANIZATION "Acme Networks"
            CONTACT-INFO "noc@example.invalid"
            DESCRIPTION  "Acme private objects."
            ::= { enterprises 9999 }

        acmeSystem   OBJECT IDENTIFIER ::= { acmeMIB 1 }

        acmeSerial OBJECT-TYPE
            SYNTAX      DisplayString (SIZE (0..64))
            MAX-ACCESS  read-only
            STATUS      current
            DESCRIPTION "The chassis serial number."
            ::= { acmeSystem 1 }

        acmeFanTable OBJECT-TYPE
            SYNTAX      SEQUENCE OF AcmeFanEntry
            MAX-ACCESS  not-accessible
            STATUS      current
            DESCRIPTION "The fans."
            ::= { acmeMIB 2 }

        acmeFanEntry OBJECT-TYPE
            SYNTAX      AcmeFanEntry
            MAX-ACCESS  not-accessible
            STATUS      current
            DESCRIPTION "One fan."
            INDEX       { acmeFanIndex }
            ::= { acmeFanTable 1 }

        AcmeFanEntry ::= SEQUENCE { acmeFanIndex Integer32, acmeFanSpeed Integer32, acmeFanState INTEGER }

        acmeFanIndex OBJECT-TYPE
            SYNTAX      Integer32 (1..64)
            MAX-ACCESS  not-accessible
            STATUS      current
            DESCRIPTION "The fan's number."
            ::= { acmeFanEntry 1 }

        acmeFanSpeed OBJECT-TYPE
            SYNTAX      Integer32
            UNITS       "rpm"
            MAX-ACCESS  read-only
            STATUS      current
            DESCRIPTION "How fast it turns."
            ::= { acmeFanEntry 2 }

        acmeFanState OBJECT-TYPE
            SYNTAX      INTEGER { ok(1), failed(2) }
            MAX-ACCESS  read-only
            STATUS      current
            DESCRIPTION "Whether it turns."
            ::= { acmeFanEntry 3 }

        END
        """;

    private static string Write(string text = AcmeMib)
    {
        string path = Path.Combine(TestFolder.Create("mib-src"), "ACME-MIB.mib");
        File.WriteAllText(path, text);
        return path;
    }

    private static FathomHost Context(Action<SnmpMibOptions> mibs, bool compiler = true)
        => FathomHost.From(new FathomConfig().WithMibs(mibs), compiler ? services => services.AddSnmpMibCompiler() : null);

    private static MibTypes Types(FathomHost fathom) => fathom.Services.GetRequiredService<MibTypes>();

    [Fact]
    public void A_compiled_module_is_types_in_a_fresh_context_with_no_compile()
    {
        string source = Write();
        new MibAssemblyCompiler().Compile(source);
        int compiles = MibAssemblyCompiler.Compiles;

        using FathomHost fathom = Context(mibs => mibs.Modules.Add(source));
        MibTypes types = Types(fathom);

        Assert.True(types.TryGetValue("ACME-MIB", out MibModuleTypes? acme));
        Assert.Equal("Fathom.Mibs.AcmeMib", acme.Class.FullName);
        Assert.True(types.TryGetTable(Oid.Parse("1.3.6.1.4.1.9999.2"), out MibObject? fans));
        Assert.Equal("acmeFanTable", fans.Name);
        Assert.Equal(compiles, MibAssemblyCompiler.Compiles);                                 // loaded from the cache, not compiled
    }

    [Fact]
    public void A_compile_is_a_span_and_a_duration_named_for_the_package()
    {
        (List<Activity> spans, List<KeyValuePair<string, object?>[]> durations) = Heard(() => new MibAssemblyCompiler().Compile(Write()));

        Activity span = Assert.Single(spans);
        Assert.Equal("Fathom.Snmp.Mib.Runtime", span.Source.Name);
        Assert.Equal(FathomTelemetryNames.SpanMibCompile, span.OperationName);
        Assert.Equal("ACME-MIB.mib", span.GetTagItem(FathomTelemetryNames.TagMibSource));           // its name, not where it is
        Assert.Equal(1, span.GetTagItem(FathomTelemetryNames.TagMibModules));
        Assert.Equal(ActivityStatusCode.Unset, span.Status);
        Assert.Empty(Assert.Single(durations));
    }

    [Fact]
    public void A_compile_that_fails_is_measured_with_what_went_wrong()
    {
        (List<Activity> spans, List<KeyValuePair<string, object?>[]> durations) = Heard(
            () => Assert.Throws<MibCompileException>(() => new MibAssemblyCompiler().Compile(Write("not a MIB"))));

        Assert.Equal(ActivityStatusCode.Error, Assert.Single(spans).Status);
        Assert.Equal("Fathom.MibCompileException", Assert.Single(Assert.Single(durations), tag => tag.Key == FathomTelemetryNames.TagErrorType).Value);
    }

    // What one compile emitted: this collection runs alone in the process, so everything heard is its own.
    private static (List<Activity> Spans, List<KeyValuePair<string, object?>[]> Durations) Heard(Action compile)
    {
        List<Activity> spans = [];
        List<KeyValuePair<string, object?>[]> durations = [];
        using var tracing = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Fathom.Snmp.Mib.Runtime",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = spans.Add,
        };
        ActivitySource.AddActivityListener(tracing);
        using var metering = new MeterListener
        {
            InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Name == FathomTelemetryNames.MibCompileDuration) listener.EnableMeasurementEvents(instrument);
            },
        };
        metering.SetMeasurementEventCallback<double>((_, _, tags, _) => durations.Add(tags.ToArray()));
        metering.Start();
        compile();
        return (spans, durations);
    }

    [Fact]
    public void A_host_compiles_its_configured_mib_text_on_start()
    {
        string source = Write();
        int compiles = MibAssemblyCompiler.Compiles;

        using FathomHost fathom = Context(mibs => mibs.Modules.Add(source));

        Assert.True(Types(fathom).ContainsKey("ACME-MIB"));
        Assert.Equal(compiles + 1, MibAssemblyCompiler.Compiles);
        Assert.Equal(MibAssemblyState.Current, MibAssemblyStore.Check(MibAssemblyStore.Entry(MibAssemblyScope.CurrentUser, source), MibAssemblyStore.PublicKeys(MibAssemblyScope.CurrentUser), out _, out _, out _));
    }

    [Fact]
    public void Changed_mib_text_is_stale_and_recompiles()
    {
        string source = Write();
        new MibAssemblyCompiler().Compile(source);
        File.WriteAllText(source, AcmeMib.Replace("\"rpm\"", "\"revolutions per minute\"", StringComparison.Ordinal));

        MibAssemblyState state = MibAssemblyStore.Check(MibAssemblyStore.Entry(MibAssemblyScope.CurrentUser, source), MibAssemblyStore.PublicKeys(MibAssemblyScope.CurrentUser), out _, out _, out string reason);
        int compiles = MibAssemblyCompiler.Compiles;
        using FathomHost fathom = Context(mibs => mibs.Modules.Add(source));
        MibTypes types = Types(fathom);

        Assert.Equal(MibAssemblyState.Stale, state);
        Assert.Contains("changed since it was compiled", reason, StringComparison.Ordinal);
        Assert.Equal(compiles + 1, MibAssemblyCompiler.Compiles);
        MibObject fans = types["ACME-MIB"].Tables["acmeFanTable"];
        var columns = (IReadOnlyList<MibObject>)fans.GetType().GetProperty("Columns")!.GetValue(fans)!;
        Assert.Equal("revolutions per minute", columns.Single(c => c.Name == "acmeFanSpeed").Units);
    }

    [Fact]
    public void Another_fathom_version_s_assembly_is_stale_and_recompiles()
    {
        string source = Write();
        MibAssemblyCompiler.Compile(source, MibAssemblyScope.CurrentUser, null, "0.0.0-older", search: null, CancellationToken.None);

        MibAssemblyState state = MibAssemblyStore.Check(MibAssemblyStore.Entry(MibAssemblyScope.CurrentUser, source), MibAssemblyStore.PublicKeys(MibAssemblyScope.CurrentUser), out _, out _, out string reason);
        int compiles = MibAssemblyCompiler.Compiles;
        using FathomHost fathom = Context(mibs => mibs.Modules.Add(source));
        MibTypes types = Types(fathom);

        Assert.Equal(MibAssemblyState.Stale, state);
        Assert.Contains("0.0.0-older", reason, StringComparison.Ordinal);
        Assert.Equal(compiles + 1, MibAssemblyCompiler.Compiles);
        Assert.True(types.ContainsKey("ACME-MIB"));
    }

    [Fact]
    public void A_tampered_assembly_is_refused_and_never_loaded()
    {
        string source = Write();
        MibAssemblyManifest manifest = new MibAssemblyCompiler().Compile(source);
        string entry = MibAssemblyStore.Entry(MibAssemblyScope.CurrentUser, source);
        string dll = Path.Combine(entry, manifest.Assembly);
        byte[] bytes = File.ReadAllBytes(dll);
        bytes[^1] ^= 0xFF;
        File.WriteAllBytes(dll, bytes);

        MibAssemblyState state = MibAssemblyStore.Check(entry, MibAssemblyStore.PublicKeys(MibAssemblyScope.CurrentUser), out _, out byte[]? loaded, out string reason);
        using FathomHost names = Context(mibs => mibs.Modules.Add(source), compiler: false);

        Assert.Equal(MibAssemblyState.Refused, state);
        Assert.Null(loaded);
        Assert.Contains("does not hash", reason, StringComparison.Ordinal);
        Assert.False(Types(names).ContainsKey("ACME-MIB"));                                 // without a compiler: names only
    }

    /// <summary><b>2012, 2014.</b> A refused assembly and a MIB that will not compile are each said, by id, and the host still composes.</summary>
    [Fact]
    public void A_refused_assembly_and_a_failed_compile_are_logged_by_id()
    {
        string tampered = Write();
        MibAssemblyManifest manifest = new MibAssemblyCompiler().Compile(tampered);
        string dll = Path.Combine(MibAssemblyStore.Entry(MibAssemblyScope.CurrentUser, tampered), manifest.Assembly);
        File.AppendAllText(dll, "planted");
        string broken = Write("this is not a MIB");
        var provider = new Microsoft.Extensions.Logging.Testing.FakeLoggerProvider();
        using var loggers = new Microsoft.Extensions.Logging.LoggerFactory([provider]);
        var mibs = new SnmpMibOptions();
        mibs.Modules.Add(tampered);
        mibs.Modules.Add(broken);

        using MibTypes types = MibTypes.Compose(mibs, new MibAssemblyCompiler(), loggers.CreateLogger("Fathom.Mib"));

        Assert.True(types.ContainsKey("ACME-MIB"));                                         // refused, said, and compiled again from its text
        Assert.Contains(provider.Collector.GetSnapshot(), record => record.Id.Id == 2012);
        Assert.Contains(provider.Collector.GetSnapshot(), record => record.Id.Id == 2014);
    }

    [Fact]
    public void An_assembly_signed_with_another_key_is_refused()
    {
        string source = Write();
        new MibAssemblyCompiler().Compile(source);
        string entry = MibAssemblyStore.Entry(MibAssemblyScope.CurrentUser, source);
        using var stranger = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        File.WriteAllBytes(Path.Combine(entry, MibAssemblyStore.SignatureFile), stranger.SignData(File.ReadAllBytes(Path.Combine(entry, MibAssemblyStore.ManifestFile)), HashAlgorithmName.SHA256));

        MibAssemblyState state = MibAssemblyStore.Check(entry, MibAssemblyStore.PublicKeys(MibAssemblyScope.CurrentUser), out _, out _, out string reason);
        using FathomHost named = Context(mibs => mibs.Modules.Add(source), compiler: false);

        Assert.Equal(MibAssemblyState.Refused, state);
        Assert.Contains("signature", reason, StringComparison.Ordinal);
        Assert.False(Types(named).ContainsKey("ACME-MIB"));                                 // its text named in the config, still refused
    }

    [Fact]
    public void A_signed_manifest_copied_to_another_sources_entry_is_refused()
    {
        string source = Write();
        new MibAssemblyCompiler().Compile(source);
        string entry = MibAssemblyStore.Entry(MibAssemblyScope.CurrentUser, source);
        string another = Path.Combine(MibAssemblyStore.Directory(MibAssemblyScope.CurrentUser),
            Path.GetFileName(entry) == "0000000000000000" ? "1111111111111111" : "0000000000000000");
        Directory.CreateDirectory(another);
        foreach (string file in Directory.EnumerateFiles(entry)) File.Copy(file, Path.Combine(another, Path.GetFileName(file)));

        MibAssemblyState state = MibAssemblyStore.Check(another, MibAssemblyStore.PublicKeys(MibAssemblyScope.CurrentUser), out _, out _, out string reason);

        Assert.Equal(MibAssemblyState.Refused, state);
        Assert.Contains("another source's cache entry", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_compiled_module_loads_without_a_compiler_from_the_text_the_configuration_names()
    {
        string source = Write();
        new MibAssemblyCompiler().Compile(source);

        using FathomHost fathom = Context(mibs => mibs.Modules.Add(source), compiler: false);

        Assert.True(Types(fathom).TryGetGroup(Oid.Parse("1.3.6.1.4.1.9999.1"), out MibObject? system));
        Assert.Equal("acmeSystem", system.Name);
    }

    [Fact]
    public void Compiling_for_all_users_into_a_cache_that_cannot_be_written_says_it_needs_elevation()
    {
        if (OperatingSystem.IsWindows()) return;                                               // the Unix mode is the fixture
        string allUsers = MibAssemblyStore.Directory(MibAssemblyScope.AllUsers);
        Directory.CreateDirectory(allUsers);
        File.SetUnixFileMode(allUsers, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            MibCompileException refused = Assert.Throws<MibCompileException>(() => new MibAssemblyCompiler().Compile(Write(), MibAssemblyScope.AllUsers));

            Assert.Contains("needs elevation", refused.Message, StringComparison.Ordinal);
        }
        finally
        {
            File.SetUnixFileMode(allUsers, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    /// <summary>
    /// <b>A cache whose key another user could write is never trusted.</b> Every entry in a scope verifies under the
    /// <c>signing.pub</c> beside it, so whoever can write that file decides what loads -- on Windows any user may create
    /// files in ProgramData, where the machine's cache is. A key writable by every user signs nothing: each entry is
    /// refused, saying why, and none is loaded.
    /// </summary>
    [Fact]
    public void A_cache_whose_key_another_user_could_write_is_never_trusted()
    {
        // The machine's signing key is written administrators-only and read back, so on Windows only an elevated
        // account compiles for all users -- the refusal an unelevated one gets is the test above's, by design.
        Assert.SkipWhen(OperatingSystem.IsWindows() && !Environment.IsPrivilegedProcess, "compiling for all users needs an elevated account on Windows");
        string source = Write(AcmeMib.Replace("ACME-MIB", "ACME-TRUST-MIB", StringComparison.Ordinal));
        new MibAssemblyCompiler().Compile(source, MibAssemblyScope.AllUsers);
        string entry = MibAssemblyStore.Entry(MibAssemblyScope.AllUsers, source);
        string key = Path.Combine(MibAssemblyStore.Directory(MibAssemblyScope.AllUsers), MibAssemblyStore.PublicKeyFile);
        Assert.Null(MibAssemblyStore.Distrusted(MibAssemblyScope.AllUsers));
        Assert.Equal(MibAssemblyState.Current, MibAssemblyStore.Check(entry, MibAssemblyStore.PublicKeys(MibAssemblyScope.AllUsers), out _, out _, out _));

        if (OperatingSystem.IsWindows())
        {
            var file = new FileInfo(key);
            System.Security.AccessControl.FileSecurity before = file.GetAccessControl();
            System.Security.AccessControl.FileSecurity opened = file.GetAccessControl();
            opened.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
                new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.WorldSid, null),
                System.Security.AccessControl.FileSystemRights.Modify, System.Security.AccessControl.AccessControlType.Allow));
            file.SetAccessControl(opened);
            try { Refused(); }
            finally { file.SetAccessControl(before); }
        }
        else
        {
            UnixFileMode was = File.GetUnixFileMode(key);
            File.SetUnixFileMode(key, was | UnixFileMode.OtherWrite);
            try { Refused(); }
            finally { File.SetUnixFileMode(key, was); }
        }

        void Refused()
        {
            Assert.Contains(MibAssemblyStore.PublicKeyFile, MibAssemblyStore.Distrusted(MibAssemblyScope.AllUsers), StringComparison.Ordinal);
            Assert.Empty(MibAssemblyStore.PublicKeys(MibAssemblyScope.AllUsers));
            Assert.Equal(MibAssemblyState.Refused, MibAssemblyStore.Check(entry, MibAssemblyStore.PublicKeys(MibAssemblyScope.AllUsers), out _, out _, out _));
        }
    }

    [Fact]
    public void A_preseeded_private_key_with_untrusted_permissions_is_never_imported_or_published()
    {
        string home = Environment.GetEnvironmentVariable("FATHOM_MIBS_HOME")!;
        Environment.SetEnvironmentVariable("FATHOM_MIBS_HOME", TestFolder.Create("mibs-preseeded"));
        try
        {
            string cache = MibAssemblyStore.Directory(MibAssemblyScope.AllUsers);
            Directory.CreateDirectory(cache);
            string privateKey = Path.Combine(cache, MibAssemblyStore.PrivateKeyFile);
            using var planted = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            File.WriteAllBytes(privateKey, planted.ExportPkcs8PrivateKey());
            if (OperatingSystem.IsWindows())
            {
                var file = new FileInfo(privateKey);
                System.Security.AccessControl.FileSecurity opened = file.GetAccessControl();
                opened.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
                    new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.WorldSid, null),
                    System.Security.AccessControl.FileSystemRights.Modify, System.Security.AccessControl.AccessControlType.Allow));
                file.SetAccessControl(opened);
            }
            else File.SetUnixFileMode(privateKey, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupWrite);

            MibCompileException refused = Assert.Throws<MibCompileException>(() => new MibAssemblyCompiler().Compile(Write(), MibAssemblyScope.AllUsers));

            Assert.Contains(MibAssemblyStore.PrivateKeyFile, refused.Message, StringComparison.Ordinal);
            Assert.False(File.Exists(Path.Combine(cache, MibAssemblyStore.PublicKeyFile)));
        }
        finally
        {
            Environment.SetEnvironmentVariable("FATHOM_MIBS_HOME", home);
        }
    }

    [Fact]
    public void A_writable_cache_ancestor_distrusts_every_entry_beneath_it()
    {
        string home = Environment.GetEnvironmentVariable("FATHOM_MIBS_HOME")!;
        string root = TestFolder.Create("mibs-writable-ancestor");
        Environment.SetEnvironmentVariable("FATHOM_MIBS_HOME", root);
        try
        {
            new MibAssemblyCompiler().Compile(Write(), MibAssemblyScope.CurrentUser);
            if (OperatingSystem.IsWindows())
            {
                var directory = new DirectoryInfo(root);
                System.Security.AccessControl.DirectorySecurity opened = directory.GetAccessControl();
                opened.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
                    new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.WorldSid, null),
                    System.Security.AccessControl.FileSystemRights.Modify, System.Security.AccessControl.AccessControlType.Allow));
                directory.SetAccessControl(opened);
            }
            else File.SetUnixFileMode(root, File.GetUnixFileMode(root) | UnixFileMode.OtherWrite);

            string? refused = MibAssemblyStore.Distrusted(MibAssemblyScope.CurrentUser);

            Assert.Contains(root, refused!, StringComparison.Ordinal);
            Assert.Empty(MibAssemblyStore.PublicKeys(MibAssemblyScope.CurrentUser));
        }
        finally
        {
            Environment.SetEnvironmentVariable("FATHOM_MIBS_HOME", home);
        }
    }

    /// <summary>The machine's folder as the system ships it is trusted: on Windows any user may create a folder in ProgramData, which is no reason to refuse the one Fathom made there.</summary>
    [Fact]
    public void The_platforms_own_folder_for_the_machines_cache_is_trusted()
    {
        string home = Environment.GetEnvironmentVariable("FATHOM_MIBS_HOME")!;
        Environment.SetEnvironmentVariable("FATHOM_MIBS_HOME", null);
        try { Assert.Null(MibAssemblyStore.DistrustedFolders(MibAssemblyScope.AllUsers, MibAssemblyStore.CacheRoot(MibAssemblyScope.AllUsers), ceiling: null)); }
        finally { Environment.SetEnvironmentVariable("FATHOM_MIBS_HOME", home); }
    }

    /// <summary>A user's cache may be reached through a link, and is held to the folder it leads to; the machine's may not.</summary>
    [Fact]
    public void A_linked_cache_is_trusted_for_its_user_as_far_as_where_it_leads()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a link needs elevation there");
        if (OperatingSystem.IsWindows()) return;
        string home = Environment.GetEnvironmentVariable("FATHOM_MIBS_HOME")!;
        string root = TestFolder.Create("mibs-linked"), elsewhere = TestFolder.Create("mibs-elsewhere");
        Environment.SetEnvironmentVariable("FATHOM_MIBS_HOME", root);
        try
        {
            foreach (string scope in (string[])["current-user", "all-users"]) Directory.CreateSymbolicLink(Path.Combine(root, scope), elsewhere);

            // The folder a test writes in is beneath the system's temporary one, which every user writes: where the link leads.
            string? user = MibAssemblyStore.DistrustedCache(MibAssemblyScope.CurrentUser);
            string? machine = MibAssemblyStore.DistrustedCache(MibAssemblyScope.AllUsers);

            Assert.DoesNotContain("symbolic link", user ?? "", StringComparison.Ordinal);
            Assert.Contains("symbolic link", machine!, StringComparison.Ordinal);

            File.SetUnixFileMode(elsewhere, File.GetUnixFileMode(elsewhere) | UnixFileMode.OtherWrite);
            Assert.StartsWith($"{elsewhere} is writable by every user", MibAssemblyStore.DistrustedCache(MibAssemblyScope.CurrentUser), StringComparison.Ordinal);
        }
        finally { Environment.SetEnvironmentVariable("FATHOM_MIBS_HOME", home); }
    }

    /// <summary>
    /// <b>A vendor module with a MAC address compiles.</b> MacAddress and PhysAddress columns are emitted as
    /// <c>System.Net.NetworkInformation.PhysicalAddress</c>, whose assembly the audit did not admit, so every module
    /// that had one -- most switch and router MIBs -- was refused before it was signed.
    /// </summary>
    [Fact]
    public void A_module_with_a_mac_address_column_compiles()
    {
        string source = Write(AcmeMib
            .Replace("DisplayString\n                FROM SNMPv2-TC;", "DisplayString, MacAddress\n                FROM SNMPv2-TC;", StringComparison.Ordinal)
            .Replace("END", """
                acmeBaseMac OBJECT-TYPE
                    SYNTAX      MacAddress
                    MAX-ACCESS  read-only
                    STATUS      current
                    DESCRIPTION "The chassis's base MAC address."
                    ::= { acmeSystem 2 }

                END
                """, StringComparison.Ordinal));

        MibAssemblyManifest compiled = new MibAssemblyCompiler().Compile(source);

        Assert.Contains("ACME-MIB", compiled.Modules);
    }

    /// <summary>
    /// <b>A module compiles the same in every culture.</b> <c>Import-SnmpMib</c> generates and compiles in the shell,
    /// under its user's culture, and a culture whose minus sign is U+2212 (sv-SE and nb-NO with ICU) wrote an
    /// enumeration's <c>-1</c> into the generated C# as <c>−1</c>, which does not compile. The generator writes its
    /// numbers in the invariant culture.
    /// </summary>
    [Fact]
    public void A_module_with_a_negative_enumeration_compiles_under_a_culture_with_another_minus_sign()
    {
        string source = Write(AcmeMib.Replace("END", """
                acmeLevel OBJECT-TYPE
                    SYNTAX      INTEGER { unknown(-1), low(1), high(2) }
                    MAX-ACCESS  read-only
                    STATUS      current
                    DESCRIPTION "A level."
                    ::= { acmeSystem 3 }

                END
                """, StringComparison.Ordinal));
        var minus = (System.Globalization.CultureInfo)System.Globalization.CultureInfo.InvariantCulture.Clone();
        minus.NumberFormat.NegativeSign = "\u2212";
        System.Globalization.CultureInfo was = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = minus;
        try
        {
            MibAssemblyManifest compiled = new MibAssemblyCompiler().Compile(source);

            Assert.Contains("ACME-MIB", compiled.Modules);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = was;
        }
    }

    /// <summary>
    /// <b>A module saved with a byte-order mark is current once compiled.</b> Its sources were hashed as re-encoded text
    /// at compile and as the file's bytes at the check, so a BOM (or any byte the re-encoding changed) made it stale the
    /// moment it was built: compiled again at every start, and never loaded from the cache.
    /// </summary>
    [Fact]
    public void A_module_saved_with_a_byte_order_mark_is_current_after_it_is_compiled()
    {
        string source = Write();
        File.WriteAllText(source, AcmeMib, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        new MibAssemblyCompiler().Compile(source);
        int compiles = MibAssemblyCompiler.Compiles;

        using FathomHost fathom = Context(mibs => mibs.Modules.Add(source));

        Assert.True(Types(fathom).TryGetValue("ACME-MIB", out _));
        Assert.Equal(compiles, MibAssemblyCompiler.Compiles);                                 // loaded from the cache, not compiled again
    }

    [Fact]
    public void A_mib_that_does_not_compile_names_its_module()
    {
        string source = Write(AcmeMib.Replace("ACME-MIB DEFINITIONS", "ACME-BROKEN-MIB DEFINITIONS", StringComparison.Ordinal).Replace("END\n", "", StringComparison.Ordinal) + "\n");
        File.WriteAllText(source, "this is not a MIB");

        MibCompileException refused = Assert.Throws<MibCompileException>(() => new MibAssemblyCompiler().Compile(source));

        Assert.Contains("holds no MIB module", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A definition the text does not let the parser read (beta SEC-012: <c>::= acmeSystem 1 }</c>) is a MIB that does not
    /// compile, refused at its line and naming it -- not an assembly quietly without it.
    /// </summary>
    [Fact]
    public void A_definition_the_parser_cannot_read_fails_the_compile_at_its_line()
    {
        string source = Write(AcmeMib.Replace("ACME-MIB DEFINITIONS", "ACME-UNREAD-MIB DEFINITIONS", StringComparison.Ordinal)
            .Replace("::= { acmeSystem 1 }", "::= acmeSystem 1 }", StringComparison.Ordinal));

        MibCompileException refused = Assert.Throws<MibCompileException>(() => new MibAssemblyCompiler().Compile(source));

        Assert.Contains("does not compile", refused.Message, StringComparison.Ordinal);
        Assert.Contains("line 23: acmeSerial: ", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>A module of macros only (beta MIB-012: SNMPv2-CONF, RFC-1212) compiles to nothing, as one of conventions only does.</summary>
    [Fact]
    public void A_module_of_macros_only_compiles_to_nothing()
    {
        string source = Write("""
            ACME-MACROS DEFINITIONS ::= BEGIN
            IMPORTS ObjectName FROM SNMPv2-SMI;
            ACME-GROUP MACRO ::=
            BEGIN
                TYPE NOTATION ::= "OBJECTS" "{" Objects "}"
                VALUE NOTATION ::= value(VALUE OBJECT IDENTIFIER)
            END
            END
            """);

        MibAssemblyManifest manifest = new MibAssemblyCompiler().Compile(source);

        Assert.Empty(manifest.Modules);
    }

    /// <summary>
    /// A module it imports that no file defines, though nothing hangs under it, is said as a warning (beta MIB-008): the
    /// types and INDEX objects it would have lent are lost, and that used to be silent.
    /// </summary>
    [Fact]
    public void A_module_imported_from_nowhere_is_a_warning_of_the_compile()
    {
        string source = Write(AcmeMib.Replace("ACME-MIB DEFINITIONS", "ACME-LENDER-MIB DEFINITIONS", StringComparison.Ordinal)
            .Replace("FROM SNMPv2-TC;", "FROM SNMPv2-TC\n    AcmeLent FROM ACME-ABSENT-MIB;", StringComparison.Ordinal));
        var said = new List<SmiDiagnostic>();

        MibAssemblyManifest manifest = new MibAssemblyCompiler().Compile(source, diagnostics: said);

        Assert.Equal(["ACME-LENDER-MIB"], manifest.Modules);
        SmiDiagnostic missing = Assert.Single(said);
        Assert.Equal(SmiSeverity.Warning, missing.Severity);
        Assert.Contains("ACME-ABSENT-MIB", missing.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// <b>MIB text is data.</b> A descriptor, a module name and a UNITS clause carrying C# — quotes, a statement,
    /// a unicode escape, a newline — come out as literals: the assembly compiles, holds no member the text named,
    /// and references nothing the audit refuses. The worst a hostile module may do is fail to compile.
    /// </summary>
    [Fact]
    public void Hostile_mib_text_is_emitted_as_literals_never_as_code()
    {
        const string Hostile = "x\"); System.IO.File.Delete(\"/tmp/y\"); //\\u0022\n#error";
        MibModuleEmitter.Entry[] entries =
        [
            new("hostileMod", "1.3.6.1.4.1.9998", "EVIL-MIB", "identity", "", "", "", "", "", "", "", ""),
            new("hostileScalar", "1.3.6.1.4.1.9998.1", "EVIL-MIB", "scalar", "DisplayString", "", "", "read-only", Hostile, Hostile, "", ""),
            new(Hostile, "1.3.6.1.4.1.9998.2", "EVIL-MIB", "scalar", "Integer32", "", "", "read-only", "", "", "", ""),
        ];
        string code = MibModuleEmitter.Fill(new MibModuleEmitter.ModuleHook("Fathom.Mibs", MibModuleEmitter.ClassOf("EVIL-MIB"), "EVIL-MIB", Declare: true), entries);

        CSharpCompilation compilation = CSharpCompilation.Create("Evil", [CSharpSyntaxTree.ParseText(code)], Basic(), new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var image = new MemoryStream();
        Microsoft.CodeAnalysis.Emit.EmitResult emitted = compilation.Emit(image);

        if (emitted.Success)
        {
            MibAssemblyAudit.Check(image.ToArray(), "EVIL-MIB");                               // nothing reaches System.IO
            INamedTypeSymbol type = compilation.GetTypeByMetadataName("Fathom.Mibs.EvilMib")!;
            Assert.DoesNotContain(type.GetMembers(), member => member.Name is "Delete" or "File");
            Assert.Contains(MibModuleEmitter.Lit(Hostile), code, StringComparison.Ordinal);   // the text, as one literal
        }

        Assert.DoesNotContain("\n#error", code, StringComparison.Ordinal);                     // a newline never escapes a comment
    }

    [Fact]
    public void The_audit_refuses_an_assembly_that_reaches_the_file_system()
    {
        CSharpCompilation compilation = CSharpCompilation.Create(
            "Reaching", [CSharpSyntaxTree.ParseText("public static class Reach { public static void Go() => System.IO.File.Delete(\"x\"); }")], Basic(), new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var image = new MemoryStream();
        Assert.True(compilation.Emit(image).Success);

        MibCompileException refused = Assert.Throws<MibCompileException>(() => MibAssemblyAudit.Check(image.ToArray(), "REACH-MIB"));

        Assert.Contains("REACH-MIB", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A module's client takes a cancellation token and answers a value task, so the audit admits those two types from
    /// <c>System.Threading</c> and nothing else there: a member whose signature hands back a <c>Task</c> is refused by
    /// that type's own name.
    /// </summary>
    [Fact]
    public void The_audit_admits_a_clients_token_and_value_task_and_nothing_else_of_threading()
    {
        byte[] client = Emitted("public static class Reads { public static System.Threading.Tasks.ValueTask<int> Read(System.Threading.CancellationToken cancellationToken = default) => new(42); }");
        byte[] escape = Emitted("public static class Escapes { public static System.Threading.Tasks.Task<int> Run(System.Threading.Tasks.ValueTask<int> read) => read.AsTask(); }");

        MibAssemblyAudit.Check(client, "CLIENT-MIB");
        MibCompileException refused = Assert.Throws<MibCompileException>(() => MibAssemblyAudit.Check(escape, "ESCAPE-MIB"));

        Assert.Contains("System.Threading.Tasks.Task`1", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A type named in a string is not a type reference, so a list of forbidden types alone is walked around by
    /// reflection: <c>Type.GetType("System.Diagnostics.Process, …").GetMethod("Start")</c> named nothing the audit
    /// looked at (design review CFG-S08). The members that turn a name into a call are refused, and so is the rest
    /// of <c>System.Reflection</c>; <c>typeof</c> and attributes, which the emitter writes, are not.
    /// </summary>
    [Fact]
    public void The_audit_refuses_reflection_by_name_and_admits_typeof()
    {
        byte[] lookup = Emitted("public static class ByName { public static object Go() => System.Type.GetType(\"System.Diagnostics.Process, System.Diagnostics.Process\")!; }");
        byte[] invoke = Emitted("public static class ByMethod { public static object Go(System.Type type) => type.GetMethod(\"Start\")!.Invoke(null, null)!; }");
        byte[] plain = Emitted("[assembly: System.Reflection.AssemblyMetadata(\"a\", \"b\")] public static class Plain { public static bool Go() => typeof(int).IsValueType; }");

        Assert.Contains("System.Type.GetType", Assert.Throws<MibCompileException>(() => MibAssemblyAudit.Check(lookup, "NAME-MIB")).Message, StringComparison.Ordinal);
        Assert.Throws<MibCompileException>(() => MibAssemblyAudit.Check(invoke, "INVOKE-MIB"));
        MibAssemblyAudit.Check(plain, "PLAIN-MIB");
        Assert.Null(MibAssemblyRules.Refusal(plain));
        Assert.Contains("not a managed assembly", MibAssemblyRules.Refusal([1, 2, 3])!, StringComparison.Ordinal);
    }

    [Fact]
    public void The_audit_refuses_the_cache_control_api()
    {
        byte[] deletion = Emitted("public static class ByCache { public static void Go() => Fathom.MibAssemblyStore.Remove(\"x\"); }");

        string? refused = MibAssemblyRules.Refusal(deletion);

        Assert.Contains(nameof(MibAssemblyStore), refused!, StringComparison.Ordinal);
        Assert.Throws<MibCompileException>(() => MibAssemblyAudit.Check(deletion, "CACHE-MIB"));
    }

    private static byte[] Emitted(string code)
    {
        CSharpCompilation compilation = CSharpCompilation.Create("Audited", [CSharpSyntaxTree.ParseText(code)], Basic(), new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var image = new MemoryStream();
        Assert.True(compilation.Emit(image).Success);
        return image.ToArray();
    }

    private static MetadataReference[] Basic()
    {
        string runtime = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        return [.. Directory.EnumerateFiles(runtime, "System*.dll").Append(Path.Combine(runtime, "netstandard.dll")).Where(File.Exists).Where(CarriesMetadata)
            .Append(typeof(MibTypes).Assembly.Location).Append(typeof(Oid).Assembly.Location)
            .Select(file => (MetadataReference)MetadataReference.CreateFromFile(file))];
    }

    // Windows keeps native libraries named System.*.Native.dll beside the assemblies; only an image with metadata is a reference.
    private static bool CarriesMetadata(string file)
    {
        using FileStream stream = File.OpenRead(file);
        using var image = new System.Reflection.PortableExecutable.PEReader(stream);
        return image.HasMetadata;
    }
}
