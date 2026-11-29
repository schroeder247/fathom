// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Immutable;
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
    public const string Namespace = "Fathom.Mibs";

    private static readonly Lazy<ImmutableArray<MetadataReference>> References = new(ReadReferences);

    /// <summary>How many compiles this process has run — what a test asks to prove a cache hit compiled nothing.</summary>
    public static int Compiles => Volatile.Read(ref _compiles);

    private static int _compiles;

    /// <inheritdoc/>
    public MibAssemblyManifest Compile(string source, MibAssemblyScope scope = MibAssemblyScope.CurrentUser, IProgress<MibCompileProgress>? progress = null, CancellationToken cancellationToken = default)
        => Compile(source, scope, progress, MibAssemblyManifest.CurrentFathomVersion, cancellationToken);

    /// <summary>The compile, stamped with a given Fathom version — the seam a test uses to make a genuine but stale entry.</summary>
    internal static MibAssemblyManifest Compile(string source, MibAssemblyScope scope, IProgress<MibCompileProgress>? progress, string fathomVersion, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        string path = Path.GetFullPath(source);
        string name = Path.GetFileName(path);
        if (!File.Exists(path)) throw new MibCompileException(name, $"Cannot find path '{path}' because it does not exist.");

        string cache = MibAssemblyStore.Directory(scope);
        using ECDsa key = SigningKey(scope, cache, name);

        // Parse: the runtime's own parser, the one the build reads modules with.
        string text = File.ReadAllText(path);
        IReadOnlyList<SmiParsedModule> parsed = SmiParser.ParseModules(text, Path.GetFileNameWithoutExtension(path));
        string[] modules = [.. parsed.Where(module => module.Definitions.Count > 0).Select(module => module.Name).Distinct(StringComparer.Ordinal)];
        if (modules.Length == 0) throw new MibCompileException(name, $"{name} holds no MIB module: no definition between DEFINITIONS ::= BEGIN and END");
        progress?.Report(new MibCompileProgress("parse", path, modules, 25));
        cancellationToken.ThrowIfCancellationRequested();

        // Generate: the same Fill the source generator calls, from the same placed corpus.
        ImmutableArray<MibModuleEmitter.Entry> shipped = MibModuleEmitter.Shipped;
        var corpus = new MibModuleEmitter.CorpusIndex([.. MibModuleEmitter.Placed(parsed.SelectMany(module => module.Definitions), shipped), .. shipped]);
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
        string entry = MibAssemblyStore.Entry(scope, path);
        string dll = assemblyName + ".dll";
        var manifest = new MibAssemblyManifest(
            modules, [new MibSourceHash(path, Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text))))],
            dll, Convert.ToHexStringLower(SHA256.HashData(bytes)), fathomVersion, MibAssemblyManifest.CurrentGeneratorVersion);
        byte[] signed = MibAssemblyStore.Serialize(manifest);
        Writable(scope, cache, name, () =>
        {
            Directory.CreateDirectory(entry);
            File.WriteAllBytes(Path.Combine(entry, dll), bytes);
            File.WriteAllBytes(Path.Combine(entry, MibAssemblyStore.ManifestFile), signed);
            File.WriteAllBytes(Path.Combine(entry, MibAssemblyStore.SignatureFile), key.SignData(signed, HashAlgorithmName.SHA256));
        });
        progress?.Report(new MibCompileProgress("sign", path, modules, 100));
        return manifest;
    }

    // The scope's private key: made on the first compile, read on every one after.
    private static ECDsa SigningKey(MibAssemblyScope scope, string cache, string source)
    {
        string privatePath = Path.Combine(cache, MibAssemblyStore.PrivateKeyFile);
        string publicPath = Path.Combine(cache, MibAssemblyStore.PublicKeyFile);
        IDataProtector? protector = scope is MibAssemblyScope.CurrentUser ? Protector(cache, source) : null;
        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        if (File.Exists(privatePath))
        {
            byte[] stored;
            try { stored = File.ReadAllBytes(privatePath); }
            catch (UnauthorizedAccessException denied) { throw NotWritable(scope, cache, source, denied); }
            key.ImportPkcs8PrivateKey(protector is null ? stored : protector.Unprotect(stored), out _);
            return key;
        }

        Writable(scope, cache, source, () =>
        {
            Directory.CreateDirectory(cache);
            byte[] secret = key.ExportPkcs8PrivateKey();
            File.WriteAllBytes(privatePath, protector is null ? secret : protector.Protect(secret));
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(privatePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            else if (scope is MibAssemblyScope.AllUsers) AdministratorsOnly(privatePath);
            File.WriteAllBytes(publicPath, key.ExportSubjectPublicKeyInfo());
        });
        return key;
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
/// <b>What a compiled MIB assembly may reach for</b>, checked in its metadata before it is signed. A MIB's types are
/// records, enums and handles over Fathom and the runtime's collections; anything that reaches the file system, a
/// process, the network, reflection emit, the loader or native code did not come from a MIB, and is refused.
/// </summary>
public static class MibAssemblyAudit
{
    private static readonly string[] AllowedAssemblies =
        ["System.Private.CoreLib", "System.Runtime", "System.Collections", "System.Net.Primitives", "System.Linq", "System.Memory", "System.ObjectModel", "netstandard", "Fathom.Core", "Fathom.Wire"];

    private static readonly string[] ForbiddenNamespaces =
        ["System.IO", "System.Net.Sockets", "System.Net.Http", "System.Reflection.Emit", "System.Runtime.Loader", "System.Security", "System.Threading"];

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
