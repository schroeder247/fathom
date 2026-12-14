// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Management.Automation;
using System.Reflection;

namespace Fathom.PowerShell;

/// <summary>
/// <b>An import that would fail later fails now, saying why.</b> A binary module's dependencies load into the session's
/// one assembly context, so whichever module loads <c>Microsoft.Extensions.Logging.Abstractions</c> first decides
/// its version for every module after it. When another module (the Az modules ship their own) already loaded an
/// older copy of an assembly Fathom ships, the first cmdlet that touches it threw <see cref="FileLoadException"/>,
/// naming neither the module that loaded it nor the fix.
/// </summary>
/// <remarks>
/// This checks, at import, every assembly the module ships against what the session already loaded from elsewhere,
/// and refuses the import naming each conflict, where it was loaded from, and the two fixes: import Fathom.Snmp
/// first, or in a session of its own. Loading each dependency in a context of its own (the isolation PowerShell's
/// guidance describes) would remove the conflict rather than name it; that changes how the module is laid out and
/// installed, and is tracked as its own piece of work.
/// </remarks>
public sealed class ModuleDependencies : IModuleAssemblyInitializer
{
    /// <summary>Check the session's loaded assemblies against the module's, and refuse the import on a conflict.</summary>
    /// <exception cref="InvalidOperationException">An assembly the module ships is already loaded at a lower version.</exception>
    public void OnImport()
    {
        string folder = Path.GetDirectoryName(typeof(ModuleDependencies).Assembly.Location) ?? string.Empty;
        if (folder.Length == 0 || !Directory.Exists(folder)) return;                     // loaded from bytes: nothing shipped beside it

        IEnumerable<(AssemblyName Name, string? Location)> loaded = AppDomain.CurrentDomain.GetAssemblies()
            .Where(assembly => !assembly.IsDynamic)
            .Select(assembly => (assembly.GetName(), (string?)assembly.Location));

        IReadOnlyList<string> conflicts = Conflicts(loaded, Needed(folder), folder);
        if (conflicts.Count > 0)
            throw new InvalidOperationException(
                $"Fathom.Snmp cannot load into this session: {string.Join("; ", conflicts)}. Another module loaded it first, and a "
                + "session holds one version of an assembly. Import Fathom.Snmp before that module, or in a session of its own (pwsh -NoProfile).");
    }

    /// <summary>
    /// The assemblies the module ships that the session already holds at a lower version, loaded from somewhere other
    /// than the module's folder, each as one line naming the versions and where the loaded one came from.
    /// </summary>
    /// <param name="loaded">What the session holds: each assembly's name and where it was loaded from.</param>
    /// <param name="shipped">What the module needs of each assembly it ships: the highest version its own assemblies reference.</param>
    /// <param name="folder">The module's folder; an assembly loaded from it is the module's own.</param>
    internal static IReadOnlyList<string> Conflicts(
        IEnumerable<(AssemblyName Name, string? Location)> loaded, IReadOnlyDictionary<string, Version> shipped, string folder)
    {
        var conflicts = new List<string>();
        foreach ((AssemblyName name, string? location) in loaded)
        {
            if (name.Name is null || !shipped.TryGetValue(name.Name, out Version? needed)) continue;
            if (location is { Length: > 0 } && string.Equals(Path.GetDirectoryName(location), folder, StringComparison.OrdinalIgnoreCase)) continue;
            if (name.Version is { } held && held < needed)
                conflicts.Add($"{name.Name} {needed} is needed, and {held} is already loaded{(location is { Length: > 0 } ? $" from {location}" : string.Empty)}");
        }

        return conflicts;
    }

    // For each assembly the module ships, the highest version any of the module's assemblies asks for: read from
    // their metadata (System.Reflection.Metadata, without loading them), since a loaded copy at that version serves
    // every one of them however new the file beside it is.
    private static Dictionary<string, Version> Needed(string folder)
    {
        string[] files = [.. Directory.EnumerateFiles(folder, "*.dll")];
        var shipped = new HashSet<string>(files.Select(Path.GetFileNameWithoutExtension).OfType<string>(), StringComparer.OrdinalIgnoreCase);
        var needed = new Dictionary<string, Version>(StringComparer.OrdinalIgnoreCase);
        foreach (string file in files)
        {
            try
            {
                using var stream = File.OpenRead(file);
                using var pe = new System.Reflection.PortableExecutable.PEReader(stream);
                if (!pe.HasMetadata) continue;                                            // a native library beside the managed ones
                System.Reflection.Metadata.MetadataReader metadata = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(pe);
                foreach (System.Reflection.Metadata.AssemblyReferenceHandle handle in metadata.AssemblyReferences)
                {
                    System.Reflection.Metadata.AssemblyReference reference = metadata.GetAssemblyReference(handle);
                    string name = metadata.GetString(reference.Name);
                    if (shipped.Contains(name) && (!needed.TryGetValue(name, out Version? known) || reference.Version > known)) needed[name] = reference.Version;
                }
            }
            catch (BadImageFormatException) { }                                           // not an assembly at all
        }

        return needed;
    }
}
