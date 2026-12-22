// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using Fathom.Mib.Generator;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Fathom;

/// <summary>
/// <b>MIB text in, a signed assembly of its types out</b> — the source generator's own emitter
/// (<c>MibModuleEmitter</c>, linked), compiled in memory with Roslyn, audited, written to a scope's cache beside a
/// manifest signed with that scope's key. The core then loads it (<see cref="MibTypes.Compose"/>) like a built-in module.
/// </summary>
/// <remarks>
/// <para>
/// <b>MIB text is data, never code.</b> Every string the emitter takes from a module is written through Roslyn's
/// literal formatter and every name through its identifier check, so a hostile module at worst fails to compile.
/// The compiled assembly is then audited (<see cref="MibAssemblyAudit"/>) before it is signed: a MIB's types never
/// need the file system, a process, a socket, reflection emit or native code, so an assembly that references any
/// of them is refused.
/// </para>
/// <para>
/// <b>The keys.</b> Each scope generates its own ECDSA P-256 key pair on its first compile. The public key is
/// world-readable beside the cache. The CurrentUser private key is protected at rest by ASP.NET Core Data
/// Protection — DPAPI on Windows; on macOS and Linux the data-protection key ring is a file in the cache, readable
/// by the user only, so the protection there is the file's permissions. The AllUsers private key is a file
/// readable by its owner only (root, or an administrator), which is why compiling for all users needs elevation.
/// </para>
/// </remarks>
public sealed class MibAssemblyCompiler : IMibAssemblyCompiler
{
    /// <summary>The namespace compiled module classes are declared in, as the built-in ones are: <c>Fathom.Mibs.AcmeMib</c>.</summary>
    public const string Namespace = MibModuleEmitter.Namespace;

    // A compile is asked for from a build's command line as from a host, so its meter is the assembly's own: there is no
    // container to take a factory from.
    private static readonly ActivitySource Source = FathomTelemetry.SourceOf<MibAssemblyCompiler>();
    private static readonly Meter Meter = new(FathomTelemetry.MeterOf<MibAssemblyCompiler>());
    private static readonly Histogram<double> Duration = Meter.CreateHistogram(
        FathomTelemetryNames.MibCompileDuration, unit: "s", description: "How long compiling a MIB file into an assembly of its types took.", advice: FathomTelemetry.Seconds);

    private static readonly Lazy<ImmutableArray<MetadataReference>> References = new(ReadReferences);

    /// <summary>How many compiles this process has run — what a test asks to prove a cache hit compiled nothing.</summary>
    public static int Compiles => Volatile.Read(ref _compiles);

    private static int _compiles;

    /// <inheritdoc/>
    public MibAssemblyManifest Compile(string source, MibAssemblyScope scope = MibAssemblyScope.CurrentUser, IProgress<MibCompileProgress>? progress = null, IEnumerable<string>? search = null, ICollection<SmiDiagnostic>? diagnostics = null, CancellationToken cancellationToken = default)
        => Compile(source, scope, progress, MibAssemblyManifest.CurrentFathomVersion, search, cancellationToken, diagnostics);

    /// <summary>The compile, stamped with a given Fathom version — the seam a test uses to make a genuine but stale entry.</summary>
    internal static MibAssemblyManifest Compile(string source, MibAssemblyScope scope, IProgress<MibCompileProgress>? progress, string fathomVersion, IEnumerable<string>? search, CancellationToken cancellationToken, ICollection<SmiDiagnostic>? diagnostics = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        string path = Path.GetFullPath(source);
        string name = Path.GetFileName(path);
        if (!File.Exists(path)) throw new MibCompileException(name, $"Cannot find path '{path}' because it does not exist.");

        return Measured(name, () =>
        {
            string cache = MibAssemblyStore.Directory(scope);
            using ECDsa key = SigningKey(scope, cache, name);
            string entry = MibAssemblyStore.Entry(scope, path);
            return Produce(path, name, entry, key, progress, fathomVersion, search, diagnostics, write => Writable(scope, cache, name, write), staged: true, cancellationToken);
        });
    }

    /// <summary>
    /// <b>Build a MIB into a folder to ship</b>, signed with <paramref name="signingKey"/> rather than a scope's key:
    /// the assembly, its manifest and the signature, for a machine whose configuration names the folder in
    /// <c>Mibs:Assemblies</c> and the key's public half in <c>Mibs:TrustedKeys</c>. <c>fathom mib build</c>.
    /// </summary>
    /// <param name="source">The MIB file.</param>
    /// <param name="output">The folder to write; created when missing.</param>
    /// <param name="signingKey">The private key to sign the manifest with.</param>
    /// <param name="search">Where the modules it imports may be found; by default the files beside it.</param>
    /// <param name="diagnostics">Where to say what built but deserves a look, as <see cref="Compile(string, MibAssemblyScope, IProgress{MibCompileProgress}?, IEnumerable{string}?, ICollection{SmiDiagnostic}?, CancellationToken)"/> does.</param>
    /// <param name="cancellationToken">Stops the build.</param>
    /// <exception cref="MibCompileException">The MIB does not compile, or what it imports is nowhere to be found.</exception>
    public static MibAssemblyManifest Build(string source, string output, ECDsa signingKey, IEnumerable<string>? search = null, ICollection<SmiDiagnostic>? diagnostics = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(signingKey);
        string path = Path.GetFullPath(source);
        string name = Path.GetFileName(path);
        if (!File.Exists(path)) throw new MibCompileException(name, $"Cannot find path '{path}' because it does not exist.");
        return Measured(name, () => Produce(path, name, Path.GetFullPath(output), signingKey, null, MibAssemblyManifest.CurrentFathomVersion, search, diagnostics, write => write(), staged: false, cancellationToken));
    }

    // One compile, whichever verb asked for it: its span, and its duration beside it. A compile waiting for the scope's
    // key is a compile taking long, so the wait is in both.
    private static MibAssemblyManifest Measured(string name, Func<MibAssemblyManifest> compile)
    {
        using Activity? activity = Source.StartActivity(FathomTelemetryNames.SpanMibCompile);
        activity?.SetTag(FathomTelemetryNames.TagMibSource, name);
        long started = TimeProvider.System.GetTimestamp();
        try
        {
            MibAssemblyManifest manifest = compile();
            Duration.Record(TimeProvider.System.GetElapsedTime(started).TotalSeconds);
            activity?.SetTag(FathomTelemetryNames.TagMibModules, manifest.Modules.Count);
            return manifest;
        }
        catch (Exception failure)
        {
            Duration.Record(TimeProvider.System.GetElapsedTime(started).TotalSeconds, new KeyValuePair<string, object?>(FathomTelemetryNames.TagErrorType, FathomErrorType.Of(failure)));
            activity.Fail(failure);
            throw;
        }
    }

    // One diagnostic as a refusal says it: at its line, naming the definition.
    private static string Said(SmiDiagnostic diagnostic)
        => (diagnostic.Line is int line ? $"line {line}: " : "") + (diagnostic.Symbol is null ? diagnostic.Message : $"{diagnostic.Symbol}: {diagnostic.Message}");

    // Parse, resolve imports, generate, compile, audit -- then write the assembly, its manifest and the signature into
    // `entry` with `key`, through `guard` (which turns a cache that cannot be written into the designed error).
    private static MibAssemblyManifest Produce(string path, string name, string entry, ECDsa key, IProgress<MibCompileProgress>? progress, string fathomVersion, IEnumerable<string>? search, ICollection<SmiDiagnostic>? diagnostics, Action<Action> guard, bool staged, CancellationToken cancellationToken)
    {
        // Parse: the runtime's own parser, the one the build reads modules with.
        (string text, MibSourceHash hash) = MibImports.ReadSource(path);
        var said = new List<SmiDiagnostic>();
        IReadOnlyList<SmiParsedModule> parsed = SmiParser.ParseModules(text, Path.GetFileNameWithoutExtension(path), said);
        // A definition the text does not let the parser read (beta SEC-012: `::= goodMib 1 }`, a brace never closed) is a
        // MIB that does not compile: refused at its line, as a compiler refuses a syntax error, rather than compiled without it.
        SmiDiagnostic[] unread = [.. said.Where(diagnostic => diagnostic.Symbol is not null)];
        if (unread.Length > 0)
            throw new MibCompileException(name,
                $"{name} does not compile: {string.Join("; ", unread.Take(5).Select(Said))}{(unread.Length > 5 ? $"; and {unread.Length - 5} more" : "")}");
        foreach (SmiDiagnostic diagnostic in said.Where(diagnostic => diagnostic.Severity is SmiSeverity.Warning)) diagnostics?.Add(diagnostic);   // not a MIB at all is refused below

        string[] modules = [.. parsed.Where(module => module.Definitions.Count > 0).Select(module => module.Name).Distinct(StringComparer.Ordinal)];
        if (modules.Length == 0)
        {
            // A module of textual conventions only (a vendor's ACME-TC) defines no object, so it has no types of its own:
            // it compiles to nothing, and is read by the modules that import it. So does one of macros only (beta MIB-012:
            // SNMPv2-CONF, RFC-1212, RFC-1215 define the grammar the others are written in). Anything else is not a MIB.
            if (parsed.Any(module => module.TextualConventions.Count > 0 || module.Macros.Count > 0))
                return new MibAssemblyManifest([], [hash], string.Empty, string.Empty, fathomVersion, MibAssemblyManifest.CurrentGeneratorVersion);
            throw new MibCompileException(name, $"{name} holds no MIB module: no definition between DEFINITIONS ::= BEGIN and END");
        }
        progress?.Report(new MibCompileProgress("parse", path, modules, 25));
        cancellationToken.ThrowIfCancellationRequested();

        // Imports: the modules this file names in IMPORTS that neither it nor the SDK defines, found in the files
        // beside it (or the ones the caller names) and placed with it -- transitively, so a vendor's MIB that hangs
        // its objects under the vendor's SMI module, typed by the vendor's TC module, compiles with all three.
        ImmutableArray<MibModuleEmitter.Entry> shipped = MibModuleEmitter.Shipped;
        MibImports imports = MibImports.Resolve(path, parsed, search, shipped, cancellationToken);
        var conventions = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (SmiTextualConvention convention in parsed.Concat(imports.Modules).SelectMany(module => module.TextualConventions))
            conventions.TryAdd(convention.Name, convention.Syntax);

        // Generate: the same Fill the source generator calls, from the same placed corpus.
        MibModuleEmitter.Entry[] placed = [.. MibModuleEmitter.Placed(parsed.Concat(imports.Modules).SelectMany(module => module.Definitions), shipped, conventions)];
        var unplaced = new HashSet<string>(parsed.SelectMany(module => module.Definitions).Select(d => d.Name), StringComparer.Ordinal);
        unplaced.ExceptWith(placed.Select(entry => entry.Name));
        // A module it imports that no file defines, with nothing hung beneath it, still costs something (beta MIB-008): the
        // types and the INDEX objects it would have lent. Said, so a table that lost its typed key is not a mystery.
        if (unplaced.Count == 0 && imports.Missing.Count > 0)
            diagnostics?.Add(new SmiDiagnostic(SmiSeverity.Warning, modules[0],
                $"imports {string.Join(", ", imports.Missing)}, which no file in {imports.Searched} defines: what it lends "
                + "(a SYNTAX, an INDEX object) is untyped; put the MIB that defines it beside this one"));
        if (unplaced.Count > 0 && imports.Missing.Count > 0)
            throw new MibCompileException(modules[0],
                $"{string.Join(", ", modules)} imports {string.Join(", ", imports.Missing)}, which no file in {imports.Searched} defines, and "
                + $"{unplaced.Count} of its definitions hang under it ({string.Join(", ", unplaced.Order(StringComparer.Ordinal).Take(5))}{(unplaced.Count > 5 ? ", ..." : "")}): "
                + "put the MIB that defines it beside this one, or name it in the configuration's Mibs");
        var corpus = new MibModuleEmitter.CorpusIndex([.. placed, .. shipped]);
        var classes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        CSharpParseOptions options = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Latest);
        SyntaxTree[] trees = [.. modules.Select(module =>
        {
            string type = MibModuleEmitter.ClassOf(module);
            for (int n = 2; !classes.Add(type); n++) type = MibModuleEmitter.ClassOf(module) + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return CSharpSyntaxTree.ParseText(MibModuleEmitter.Fill(new MibModuleEmitter.ModuleHook(Namespace, type, module, Declare: true), corpus), options, cancellationToken: cancellationToken);
        })];
        progress?.Report(new MibCompileProgress("generate", path, modules, 50));

        // Compile: in memory, against the host's own Fathom and runtime.
        string assemblyName = "Fathom.Mibs." + new string([.. modules[0].Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' ? c : '_')]);
        CSharpCompilation compilation = CSharpCompilation.Create(
            assemblyName, trees, References.Value,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release, nullableContextOptions: NullableContextOptions.Enable));
        using var image = new MemoryStream();
        Interlocked.Increment(ref _compiles);
        Microsoft.CodeAnalysis.Emit.EmitResult emitted = compilation.Emit(image, cancellationToken: cancellationToken);
        if (!emitted.Success)
        {
            string[] errors = [.. emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Take(5).Select(d => d.ToString())];
            throw new MibCompileException(modules[0], $"{string.Join(", ", modules)} did not compile to types ({errors.Length} error(s) shown): {string.Join("; ", errors)}");
        }

        byte[] bytes = image.ToArray();
        MibAssemblyAudit.Check(bytes, modules[0]);
        progress?.Report(new MibCompileProgress("compile", path, modules, 75));

        // Sign and write: the assembly, then the manifest that names its hash, then the signature over the manifest.
        string dll = assemblyName + ".dll";
        var manifest = new MibAssemblyManifest(
            modules, [hash, .. imports.Sources],
            dll, Convert.ToHexStringLower(SHA256.HashData(bytes)), fathomVersion, MibAssemblyManifest.CurrentGeneratorVersion);
        byte[] signed = MibAssemblyStore.Serialize(manifest);
        guard(() =>
        {
            // A cache entry is written whole beside itself and moved into place: a reader -- another process loading
            // the cache, `fathom mib verify` -- sees the old entry or the new one, never a manifest whose signature is
            // not written yet, which it would report as refused. An output folder the caller named is theirs, and is
            // written into as it is.
            string into = staged ? $"{entry}.{Guid.NewGuid():N}.partial" : entry;
            Directory.CreateDirectory(into);
            File.WriteAllBytes(Path.Combine(into, dll), bytes);
            File.WriteAllBytes(Path.Combine(into, MibAssemblyStore.ManifestFile), signed);
            File.WriteAllBytes(Path.Combine(into, MibAssemblyStore.SignatureFile), key.SignData(signed, HashAlgorithmName.SHA256));
            if (!staged) return;
            if (Directory.Exists(entry))
            {
                string old = $"{entry}.{Guid.NewGuid():N}.old";
                Directory.Move(entry, old);
                Directory.Move(into, entry);
                MibAssemblyStore.Remove(old);
            }
            else Directory.Move(into, entry);
        });
        progress?.Report(new MibCompileProgress("sign", path, modules, 100));
        return manifest;
    }

    // The scope's private key: made on the first compile, read on every one after. Two first compiles at once --
    // two shells importing, two tests -- must agree on ONE key, or one's private key and the other's public key end
    // up on disk and every manifest the other signed is refused. So the key is made, read and published under the
    // scope's lock (KeyLock), one compile at a time across every process of the user, and each after the first reads
    // the key the first one made.
    //
    // §0a, why a lock and not an atomic create. File.Move(overwrite: false) is not one on Unix: the runtime lstat()s
    // the destination and then rename()s, and rename replaces (dotnet/runtime FileSystem.Unix.cs, MoveFile) -- so two
    // compiles that both found no key both "won", and the later replaced a key the earlier had already signed with.
    // Eight threads moving into one path, 300 times on macOS: 290 rounds had more than one winner. FileMode.CreateNew
    // (O_EXCL) does pick one winner, but a loser can then read the winner's file before it is whole, and FileShare.None
    // is a try-lock (a non-blocking flock on Unix), so waiting on either is a retry loop (SnmpEngineIdentity's lock
    // file is one). A named Mutex is the platform's own cross-process wait: no retry, no sleep, and a holder that dies
    // releases it.
    private static ECDsa SigningKey(MibAssemblyScope scope, string cache, string source)
    {
        using Mutex gate = KeyLock(scope, cache, source);
        try { gate.WaitOne(); }
        catch (AbandonedMutexException) { /* held now; the compile that died holding it left no half-made key, as both are moved into place whole */ }

        try { return ReadOrMakeKey(scope, cache, source); }
        finally { gate.ReleaseMutex(); }
    }

    // Under the scope's lock: read the private key, or make it when there is none, and see that the public key beside
    // it is its own. The key is the caller's on success and disposed here on any failure.
    private static ECDsa ReadOrMakeKey(MibAssemblyScope scope, string cache, string source)
    {
        string privatePath = Path.Combine(cache, MibAssemblyStore.PrivateKeyFile);
        string publicPath = Path.Combine(cache, MibAssemblyStore.PublicKeyFile);
        IDataProtector? protector = scope is MibAssemblyScope.CurrentUser ? Protector(cache, source) : null;
        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        try
        {
            if (!File.Exists(privatePath))
            {
                // Written aside and moved into place, so a compile killed mid-write never leaves a truncated key that
                // every compile after would fail to read.
                Writable(scope, cache, source, () =>
                {
                    Directory.CreateDirectory(cache);
                    string aside = privatePath + "." + Guid.NewGuid().ToString("N");
                    byte[] secret = key.ExportPkcs8PrivateKey();
                    File.WriteAllBytes(aside, protector is null ? secret : protector.Protect(secret));
                    if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(aside, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                    else if (scope is MibAssemblyScope.AllUsers) AdministratorsOnly(aside);
                    File.Move(aside, privatePath);
                });
            }

            byte[] stored;
            try { stored = File.ReadAllBytes(privatePath); }
            catch (UnauthorizedAccessException denied) { throw NotWritable(scope, cache, source, denied); }
            key.ImportPkcs8PrivateKey(protector is null ? stored : protector.Unprotect(stored), out _);

            // The public key is the private key's: placed when missing, replaced only when it is not the private key's
            // (left from a cache whose private key was replaced), and never rewritten when it already holds -- loaders in
            // other processes read it without the lock, and Windows refuses to replace a file another process holds open.
            byte[] published = key.ExportSubjectPublicKeyInfo();
            Writable(scope, cache, source, () =>
            {
                if (File.Exists(publicPath) && File.ReadAllBytes(publicPath).AsSpan().SequenceEqual(published)) return;
                string aside = publicPath + "." + Guid.NewGuid().ToString("N");
                File.WriteAllBytes(aside, published);
                // Readable by every loader, writable by its owner alone: the key is what every entry verifies under
                // (MibAssemblyStore.Distrusted refuses one anyone else could write).
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(aside, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
                else if (scope is MibAssemblyScope.AllUsers) AdministratorsWriteUsersRead(aside);
                File.Move(aside, publicPath, overwrite: true);
            });

            return key;
        }
        catch
        {
            key.Dispose();
            throw;
        }
    }

    // A scope's key lock: one named Mutex per cache, for the current user, across every session -- on Unix each shell is
    // a session of its own, and two shells importing must still take turns. CurrentUserOnly keeps another user from
    // opening or holding it. The machine's cache is written as root (one user) or by a Windows administrator; a second
    // administrator compiling into it at the same moment is denied the first one's lock and refused, rather than racing.
    private static Mutex KeyLock(MibAssemblyScope scope, string cache, string source)
    {
        string name = "Fathom.Mib.SigningKey." + Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(cache))))[..32];
        try { return new Mutex(initiallyOwned: false, name, new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = false }); }
        catch (Exception failed) when (failed is WaitHandleCannotBeOpenedException or IOException or UnauthorizedAccessException)
        {
            throw new MibCompileException(source, $"the {scope} MIB cache's signing key at {cache} cannot be locked for this compile (mutex {name}): {failed.Message}", failed);
        }
    }

    private static IDataProtector Protector(string cache, string source)
    {
        string ring = Path.Combine(cache, "protection");
        Writable(MibAssemblyScope.CurrentUser, cache, source, () =>
        {
            Directory.CreateDirectory(ring);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(ring, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        });
        // The framework's own composition of Data Protection, keyed to this ring: DPAPI-protected keys on Windows,
        // a key file readable by the user only elsewhere.
        IServiceCollection services = new ServiceCollection();
        services.AddDataProtection().SetApplicationName("Fathom").PersistKeysToFileSystem(new DirectoryInfo(ring));
        using ServiceProvider provider = services.BuildServiceProvider();
        return provider.GetRequiredService<IDataProtectionProvider>().CreateProtector("Fathom.Mib.SigningKey");
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void AdministratorsOnly(string path)
    {
        var security = new System.Security.AccessControl.FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
            new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.BuiltinAdministratorsSid, null),
            System.Security.AccessControl.FileSystemRights.FullControl, System.Security.AccessControl.AccessControlType.Allow));
        new FileInfo(path).SetAccessControl(security);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void AdministratorsWriteUsersRead(string path)
    {
        var security = new System.Security.AccessControl.FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (System.Security.Principal.WellKnownSidType writer in (System.Security.Principal.WellKnownSidType[])[System.Security.Principal.WellKnownSidType.BuiltinAdministratorsSid, System.Security.Principal.WellKnownSidType.LocalSystemSid])
            security.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
                new System.Security.Principal.SecurityIdentifier(writer, null),
                System.Security.AccessControl.FileSystemRights.FullControl, System.Security.AccessControl.AccessControlType.Allow));
        security.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
            new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.BuiltinUsersSid, null),
            System.Security.AccessControl.FileSystemRights.ReadAndExecute, System.Security.AccessControl.AccessControlType.Allow));
        new FileInfo(path).SetAccessControl(security);
    }

    private static void Writable(MibAssemblyScope scope, string cache, string source, Action write)
    {
        try { write(); }
        catch (UnauthorizedAccessException denied) { throw NotWritable(scope, cache, source, denied); }
        catch (IOException failed) { throw NotWritable(scope, cache, source, failed); }
    }

    private static MibCompileException NotWritable(MibAssemblyScope scope, string cache, string source, Exception inner)
        => new(source, scope is MibAssemblyScope.AllUsers
            ? $"the AllUsers MIB cache at {cache} cannot be written: compiling for all users needs elevation (run as an administrator, or as root), or use -Scope CurrentUser"
            : $"the CurrentUser MIB cache at {cache} cannot be written: {inner.Message}", inner);

    // The host's runtime and Fathom, as metadata: what the generated code may name and nothing else.
    private static ImmutableArray<MetadataReference> ReadReferences()
    {
        // A single-file host keeps its assemblies inside the bundle, with no path to read them from, unless it was published
        // to extract them (IncludeAllContentForSelfExtract, as fathom's release is); say so rather than fail inside Roslyn.
        if (typeof(object).Assembly.Location.Length == 0 || typeof(MibTypes).Assembly.Location.Length == 0)
            throw new MibCompileException(string.Empty, "this host is a single-file app whose assemblies have no path on disk, so a MIB cannot be compiled here: publish it with IncludeAllContentForSelfExtract=true");
        string runtime = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        IEnumerable<string> framework = Directory.EnumerateFiles(runtime, "*.dll")
            .Where(file => Path.GetFileName(file) is var name && (name.StartsWith("System.", StringComparison.Ordinal) || name is "netstandard.dll" or "mscorlib.dll"))
            .Where(CarriesMetadata);
        IEnumerable<string> fathom = new[] { typeof(MibTypes).Assembly, typeof(Snmp.Oid).Assembly }.Select(assembly => assembly.Location).Distinct(StringComparer.Ordinal);
        return [.. framework.Concat(fathom).Select(file => (MetadataReference)MetadataReference.CreateFromFile(file))];
    }

    // On Windows the runtime directory also holds native libraries named like assemblies (System.IO.Compression.Native.dll),
    // and a native image is no reference: Roslyn refuses it with CS0009 and the whole compile fails. Linux and macOS name
    // theirs .so and .dylib, which is why this surfaced only when CI first ran on Windows. The PE header says which is which.
    private static bool CarriesMetadata(string file)
    {
        try
        {
            using FileStream stream = File.OpenRead(file);
            using var image = new PEReader(stream);
            return image.HasMetadata;
        }
        catch (BadImageFormatException) { return false; }
    }
}

/// <summary>
/// <b>The modules a MIB file imports, found as text.</b> A module the SDK ships, or the base SMI every module
/// may assume, needs nothing; any other is looked for by name among the candidate files -- by default the files
/// beside the one being compiled, which is how vendors ship MIBs -- read, and followed for its own imports.
/// </summary>
internal sealed partial record MibImports(IReadOnlyList<SmiParsedModule> Modules, IReadOnlyList<MibSourceHash> Sources, IReadOnlyList<string> Missing, string Searched)
{
    // The SMI's own modules (RFC 1155/1212/1215, RFC 2578-2580): they define the language, and every module imports them.
    private static readonly FrozenSet<string> Base = new[]
    {
        "SNMPv2-SMI", "SNMPv2-TC", "SNMPv2-CONF", "RFC1155-SMI", "RFC-1212", "RFC-1215", "RFC1065-SMI", "RFC1213-MIB", "RFC-1213",
    }.ToFrozenSet(StringComparer.Ordinal);

    // Which modules a file declares, by its headers, cached by path and write time: importing a directory of thousands
    // of files asks this of every file for every file, and must not read each one thousands of times.
    private static readonly ConcurrentDictionary<string, (DateTime Written, string[] Modules)> Declared = new(StringComparer.Ordinal);

    public static MibImports Resolve(string path, IReadOnlyList<SmiParsedModule> parsed, IEnumerable<string>? search, ImmutableArray<MibModuleEmitter.Entry> shipped, CancellationToken cancellationToken)
    {
        var known = new HashSet<string>(Base, StringComparer.Ordinal);
        foreach (MibModuleEmitter.Entry entry in shipped)
            foreach (string module in entry.Modules.Split(',')) known.Add(module.Trim());
        foreach (SmiParsedModule module in parsed) known.Add(module.Name);

        string folder = Path.GetDirectoryName(path)!;
        string[] candidates = [.. (search ?? MibDirectoryLoader.Files(folder)).Select(Path.GetFullPath).Where(file => !string.Equals(file, path, StringComparison.Ordinal) && File.Exists(file)).Distinct(StringComparer.Ordinal)];
        string searched = search is null ? folder : $"the {candidates.Length} file(s) the configuration names";
        var byModule = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string candidate in candidates)
            foreach (string module in ModulesIn(candidate)) byModule.TryAdd(module, candidate);

        var modules = new List<SmiParsedModule>();
        var sources = new List<MibSourceHash>();
        var missing = new SortedSet<string>(StringComparer.Ordinal);
        var read = new HashSet<string>(StringComparer.Ordinal);
        var wanted = new Queue<string>(parsed.SelectMany(module => module.Imports));
        while (wanted.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string module = wanted.Dequeue();
            if (known.Contains(module)) continue;
            if (!byModule.TryGetValue(module, out string? file)) { missing.Add(module); known.Add(module); continue; }
            if (!read.Add(file)) continue;
            (string text, MibSourceHash hash) = ReadSource(file);
            sources.Add(hash);
            foreach (SmiParsedModule dependency in SmiParser.ParseModules(text, Path.GetFileNameWithoutExtension(file)))
            {
                known.Add(dependency.Name);
                modules.Add(dependency);
                foreach (string next in dependency.Imports) wanted.Enqueue(next);
            }
        }

        return new MibImports(modules, sources, [.. missing], searched);
    }

    // A source is hashed as the bytes on disk -- the bytes the cache's currency check reads (MibAssemblyStore.Hash) --
    // and decoded as File.ReadAllText decodes them. Hashing the decoded text instead dropped a byte order mark, so a
    // module saved by an editor that writes one never matched its own manifest and was compiled again on every load.
    internal static (string Text, MibSourceHash Hash) ReadSource(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        using var reader = new StreamReader(new MemoryStream(bytes), System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return (reader.ReadToEnd(), new MibSourceHash(path, Convert.ToHexStringLower(SHA256.HashData(bytes))));
    }

    private static string[] ModulesIn(string file)
    {
        DateTime written = File.GetLastWriteTimeUtc(file);
        if (Declared.TryGetValue(file, out var cached) && cached.Written == written) return cached.Modules;
        string[] modules = [.. Header().Matches(File.ReadAllText(file)).Select(match => match.Groups[1].Value).Distinct(StringComparer.Ordinal)];
        Declared[file] = (written, modules);
        return modules;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"(?m)^[ \t]*([A-Za-z][A-Za-z0-9-]*)[ \t\r\n]+DEFINITIONS(?:[ \t\r\n]+[A-Z]+[ \t\r\n]+TAGS)?[ \t\r\n]*::=[ \t\r\n]*BEGIN")]
    private static partial System.Text.RegularExpressions.Regex Header();
}

/// <summary>
/// <b>What a compiled MIB assembly may reach for</b>, checked in its metadata before it is signed. A MIB's types are
/// records, enums and handles over Fathom and the runtime's collections; anything that reaches the file system, a
/// process, the network, reflection emit, the loader or native code did not come from a MIB, and is refused.
/// </summary>
public static class MibAssemblyAudit
{
    private static readonly string[] AllowedAssemblies =
        ["System.Private.CoreLib", "System.Runtime", "System.Collections", "System.Net.Primitives", "System.Net.NetworkInformation", "System.Linq", "System.Memory", "System.ObjectModel", "netstandard", "Fathom.Snmp.Core", "Fathom.Snmp.Wire"];

    private static readonly string[] ForbiddenNamespaces =
        ["System.IO", "System.Net.Sockets", "System.Net.Http", "System.Net.NetworkInformation", "System.Reflection.Emit", "System.Runtime.Loader", "System.Security", "System.Threading"];

    // The types a module's client needs from refused namespaces, each inert. From System.Threading: the token a caller
    // cancels with, and the value a read answers; everything else there -- Thread, Task, Timer, ThreadPool -- stays
    // refused, and a member whose signature hands back a Task (ValueTask.AsTask) names Task, so it is refused by that
    // name. From System.Net.NetworkInformation: PhysicalAddress, the BCL's home for a MacAddress column (RFC 2579);
    // the rest of that assembly -- Ping, NetworkInterface -- reaches the host, and stays refused.
    private static readonly string[] AdmittedTypes = ["System.Threading.CancellationToken", "System.Threading.Tasks.ValueTask`1", "System.Net.NetworkInformation.PhysicalAddress"];

    private static readonly string[] ForbiddenTypes =
        ["System.Diagnostics.Process", "System.Diagnostics.ProcessStartInfo", "System.Reflection.Assembly", "System.Activator", "System.AppDomain", "System.Environment",
         "System.Runtime.InteropServices.Marshal", "System.Runtime.InteropServices.NativeLibrary", "System.Runtime.InteropServices.DllImportAttribute", "System.Runtime.InteropServices.LibraryImportAttribute"];

    /// <summary>Refuse an assembly that reaches beyond what a MIB's types need.</summary>
    /// <param name="image">The assembly, as emitted.</param>
    /// <param name="module">The module it was compiled from, for the error.</param>
    /// <exception cref="MibCompileException">It references an assembly, a type or native code a MIB never needs.</exception>
    public static void Check(byte[] image, string module)
    {
        ArgumentNullException.ThrowIfNull(image);
        using var pe = new PEReader(ImmutableArray.Create(image));
        MetadataReader metadata = pe.GetMetadataReader();

        foreach (AssemblyReferenceHandle handle in metadata.AssemblyReferences)
        {
            string name = metadata.GetString(metadata.GetAssemblyReference(handle).Name);
            if (!AllowedAssemblies.Contains(name, StringComparer.Ordinal))
                throw Refused(module, $"it references the assembly {name}");
        }

        if (System.Reflection.Metadata.Ecma335.MetadataReaderExtensions.GetTableRowCount(metadata, System.Reflection.Metadata.Ecma335.TableIndex.ModuleRef) > 0) throw Refused(module, "it references native code (a module reference)");
        foreach (MethodDefinitionHandle handle in metadata.MethodDefinitions)
            if ((metadata.GetMethodDefinition(handle).Attributes & MethodAttributes.PinvokeImpl) != 0) throw Refused(module, "it declares a P/Invoke");

        foreach (TypeReferenceHandle handle in metadata.TypeReferences)
        {
            TypeReference type = metadata.GetTypeReference(handle);
            string ns = metadata.GetString(type.Namespace);
            string full = ns.Length == 0 ? metadata.GetString(type.Name) : $"{ns}.{metadata.GetString(type.Name)}";
            if (AdmittedTypes.Contains(full, StringComparer.Ordinal)) continue;
            if (ForbiddenNamespaces.Any(forbidden => ns == forbidden || ns.StartsWith(forbidden + ".", StringComparison.Ordinal)) || ForbiddenTypes.Contains(full, StringComparer.Ordinal))
                throw Refused(module, $"it references {full}");
        }
    }

    private static MibCompileException Refused(string module, string why)
        => new(module, $"{module}'s compiled assembly was refused before signing: {why}, which no MIB's types need");
}

/// <summary>Registering the MIB compiler, so a context compiles its configuration's MIB text into types at start.</summary>
public static class FathomMibCompilerServiceCollectionExtensions
{
    /// <summary>
    /// Compile the MIB text the configuration's <c>Mibs:</c> section names into the user's cache when an entry is
    /// missing or stale, so its modules are types (<see cref="MibTypes"/>) as well as names.
    /// </summary>
    /// <param name="services">The collection.</param>
    public static IServiceCollection AddSnmpMibCompiler(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IMibAssemblyCompiler, MibAssemblyCompiler>();
        return services;
    }
}
