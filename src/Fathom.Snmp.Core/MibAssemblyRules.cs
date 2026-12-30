// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace Fathom;

/// <summary>
/// <b>What a compiled MIB assembly may reach for</b>, read from its metadata. A MIB's types are records, enums and
/// handles over Fathom and the runtime's collections; anything that reaches the file system, a process, the network,
/// reflection, the loader or native code did not come from a MIB.
/// </summary>
/// <remarks>
/// The compiler asks before it signs, and the loader asks again of the bytes it is about to load: a signature says
/// who built an assembly, not what is in it, and the loader used to take the first for the second. The runtime has no
/// sandbox, so this is a structural check and not a boundary; it refuses what the emitter never writes.
/// </remarks>
public static class MibAssemblyRules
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
         "System.Runtime.InteropServices.Marshal", "System.Runtime.InteropServices.NativeLibrary", "System.Runtime.InteropServices.DllImportAttribute", "System.Runtime.InteropServices.LibraryImportAttribute",
         "Fathom.MibAssemblyStore"];

    // Reflection by name walks around a list of type references: a type named in a string is not one. The emitter
    // writes typeof and attributes, never a lookup, so the members that turn a string into code are refused by name.
    private static readonly (string Type, string Member)[] ForbiddenMembers =
    [
        ("System.Type", "GetType"), ("System.Type", "GetMethod"), ("System.Type", "GetMethods"), ("System.Type", "GetMember"), ("System.Type", "GetMembers"),
        ("System.Type", "GetConstructor"), ("System.Type", "GetConstructors"), ("System.Type", "InvokeMember"), ("System.Type", "GetTypeFromProgID"), ("System.Type", "GetTypeFromCLSID"),
        ("System.Delegate", "DynamicInvoke"), ("System.Delegate", "CreateDelegate"),
    ];

    /// <summary>Why an assembly reaches beyond what a MIB's types need, or <see langword="null"/> when it does not.</summary>
    /// <param name="image">The assembly's bytes.</param>
    public static string? Refusal(byte[] image)
    {
        ArgumentNullException.ThrowIfNull(image);
        try
        {
            using var pe = new PEReader(ImmutableArray.Create(image));
            MetadataReader metadata = pe.GetMetadataReader();

            foreach (AssemblyReferenceHandle handle in metadata.AssemblyReferences)
            {
                string name = metadata.GetString(metadata.GetAssemblyReference(handle).Name);
                if (!AllowedAssemblies.Contains(name, StringComparer.Ordinal)) return $"it references the assembly {name}";
            }

            if (System.Reflection.Metadata.Ecma335.MetadataReaderExtensions.GetTableRowCount(metadata, System.Reflection.Metadata.Ecma335.TableIndex.ModuleRef) > 0)
                return "it references native code (a module reference)";
            foreach (MethodDefinitionHandle handle in metadata.MethodDefinitions)
                if ((metadata.GetMethodDefinition(handle).Attributes & MethodAttributes.PinvokeImpl) != 0) return "it declares a P/Invoke";

            foreach (TypeReferenceHandle handle in metadata.TypeReferences)
            {
                (string ns, string full) = Name(metadata, handle);
                if (AdmittedTypes.Contains(full, StringComparer.Ordinal)) continue;
                if (ForbiddenNamespaces.Any(forbidden => ns == forbidden || ns.StartsWith(forbidden + ".", StringComparison.Ordinal)) || ForbiddenTypes.Contains(full, StringComparer.Ordinal))
                    return $"it references {full}";
                // System.Reflection holds the assembly-level attributes every compiled assembly carries; they are
                // data. Everything else there (MethodInfo, MethodBase, FieldInfo) is how a name becomes a call.
                if (ns == "System.Reflection" && !full.EndsWith("Attribute", StringComparison.Ordinal)) return $"it references {full}";
            }

            foreach (MemberReferenceHandle handle in metadata.MemberReferences)
            {
                MemberReference member = metadata.GetMemberReference(handle);
                if (member.Parent.Kind != HandleKind.TypeReference) continue;
                string type = Name(metadata, (TypeReferenceHandle)member.Parent).Full;
                string name = metadata.GetString(member.Name);
                if (ForbiddenMembers.Contains((type, name))) return $"it calls {type}.{name}";
            }

            return null;
        }
        catch (BadImageFormatException unreadable)
        {
            return $"it is not a managed assembly ({unreadable.Message})";
        }
    }

    private static (string Namespace, string Full) Name(MetadataReader metadata, TypeReferenceHandle handle)
    {
        TypeReference type = metadata.GetTypeReference(handle);
        string ns = metadata.GetString(type.Namespace);
        return (ns, ns.Length == 0 ? metadata.GetString(type.Name) : $"{ns}.{metadata.GetString(type.Name)}");
    }
}
