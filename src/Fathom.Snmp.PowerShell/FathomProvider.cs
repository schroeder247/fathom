// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Collections.ObjectModel;
using System.Management.Automation;
using System.Management.Automation.Provider;
using System.Management.Automation.Runspaces;
using Fathom.Snmp;

namespace Fathom.PowerShell;

/// <summary>
/// <b>The environment as a drive.</b> <c>Fathom:\acme\hq\core-1</c> is a device; beneath it, the modules it
/// implements (<c>IF-MIB\ifTable</c> lists rows, <c>SNMPv2-MIB\sysName</c> reads a value), its <c>neighbors</c>
/// (LLDP) and its <c>arp</c> cache. A path is containment, so every device has exactly one; a neighbour is not
/// contained in the device that hears it, so it is a leaf — a link, carrying the neighbour's own <c>Path</c>
/// when it is a device in the tree — and the pivot is <c>Set-Location (Get-Item …\neighbors\core-2).Path</c>,
/// or the pipeline: <c>Get-SnmpNeighbor core-1 | Get-SnmpNeighbor</c>. Nothing is read until it is listed:
/// a folder is a promise, an item is a GET or a walk.
/// </summary>
[CmdletProvider("Fathom", ProviderCapabilities.None)]
public sealed class FathomProvider : NavigationCmdletProvider
{
    /// <inheritdoc/>
    protected override Collection<PSDriveInfo> InitializeDefaultDrives()
        => [new PSDriveInfo("Fathom", ProviderInfo, string.Empty, "The context: environments, scopes, devices, their modules, neighbours and ARP caches", null)];

    /// <inheritdoc/>
    protected override bool IsValidPath(string path) => true;

    /// <inheritdoc/>
    protected override bool ItemExists(string path) => Resolve(path) is not null;

    /// <inheritdoc/>
    protected override bool IsItemContainer(string path) => Resolve(path)?.IsContainer == true;

    /// <inheritdoc/>
    protected override bool HasChildItems(string path) => Resolve(path) is { IsContainer: true } at && at.Children().Any();

    /// <inheritdoc/>
    protected override void GetItem(string path)
    {
        Location at = Resolve(path) ?? throw new ItemNotFoundException($"{Full(path)} does not exist");
        WriteItemObject(at.Item(), Full(path), at.IsContainer);
    }

    /// <inheritdoc/>
    protected override void GetChildItems(string path, bool recurse)
    {
        Location at = Resolve(path) ?? throw new ItemNotFoundException($"{Full(path)} does not exist");
        foreach (Location child in at.Children())
        {
            string childPath = Full(Join(path, child.Name));
            WriteItemObject(child.Item(), childPath, child.IsContainer);
            if (recurse && child.IsContainer && child is not TargetLocation) GetChildItems(Join(path, child.Name), recurse);
        }
    }

    /// <inheritdoc/>
    protected override void GetChildNames(string path, ReturnContainers returnContainers)
    {
        Location at = Resolve(path) ?? throw new ItemNotFoundException($"{Full(path)} does not exist");
        foreach (Location child in at.Children())
            WriteItemObject(child.Name, Full(Join(path, child.Name)), child.IsContainer);
    }

    // One separator on the whole drive: the platform provider's own (`\` on Windows, `/` elsewhere), which is
    // what PowerShell itself writes in Get-Location. A path written with either is read (Resolve splits on
    // both), and every path this provider writes -- PSPath, a neighbour's or an ARP entry's Path -- uses that
    // one, where it used to write `\` beside the shell's `/` (L8).
    private static readonly char Separator = Path.DirectorySeparatorChar;

    private static string Join(string path, string child) => path.Length == 0 ? child : path.TrimEnd('\\', '/') + Separator + child;

    private string Full(string path) => (PSDriveInfo?.Name ?? "Fathom") + ":" + Separator + path.Replace('\\', Separator).Replace('/', Separator).Trim(Separator);

    private static Location? Resolve(string path)
    {
        FathomContext context = FathomContexts.Current(Runspace.DefaultRunspace);
        Location at = new RootLocation(context);
        string trimmed = path ?? string.Empty;
        int colon = trimmed.IndexOf(':', StringComparison.Ordinal);
        if (colon >= 0 && trimmed[..colon].Equals("Fathom", StringComparison.OrdinalIgnoreCase)) trimmed = trimmed[(colon + 1)..];
        foreach (string segment in trimmed.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (at.Child(segment) is not { } next) return null;
            at = next;
        }

        return at;
    }

    // ── the locations ──────────────────────────────────────────────────────────────────────────────

    private abstract class Location(string name, bool isContainer)
    {
        public string Name { get; } = name;
        public bool IsContainer { get; } = isContainer;
        public abstract object Item();
        public virtual IEnumerable<Location> Children() => [];
        public Location? Child(string name) => Children().FirstOrDefault(child => string.Equals(child.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    private sealed class RootLocation(FathomContext context) : Location(string.Empty, true)
    {
        public override object Item() => context.Environments;
        public override IEnumerable<Location> Children() => context.Environments.Scopes.OfType<FathomEnvironment>().Select(e => new ScopeLocation(context, e));
    }

    private sealed class ScopeLocation(FathomContext context, IFathomScope scope) : Location(scope.Name, true)
    {
        public override object Item() => scope;
        public override IEnumerable<Location> Children()
        {
            foreach (IFathomScope inner in scope.Scopes) yield return new ScopeLocation(context, inner);
            foreach (SnmpTarget target in scope.Targets.Select(node => node.Target))
                if (scope.TryGet(target.Name, out IFathomTargetNode? node) && node.Target.Name == target.Name && IsOwn(scope, node)) yield return new TargetLocation(context, node);
        }

        // A scope's Targets are everything beneath it; only the ones directly beneath are its children here.
        private static bool IsOwn(IFathomScope scope, IFathomTargetNode node) => scope.Children.Contains(node);
    }

    private sealed class TargetLocation(FathomContext context, IFathomTargetNode node) : Location(node.Target.Name, true)
    {
        public override object Item() => node.Target;
        public override IEnumerable<Location> Children()
        {
            yield return new NeighborsLocation(context, node);
            yield return new ArpLocation(context, node);
            // The modules the device said it implements, when it has been asked; the standard ones otherwise.
            IEnumerable<string> modules = node.Target.Identity is { Modules.Count: > 0 } who ? who.Modules : Standard;
            foreach (string module in modules)
                if (context.Mib.Modules.TryGetValue(module, out MibModule? known)) yield return new ModuleLocation(context, node, known);
        }

        private static readonly string[] Standard = ["SNMPv2-MIB", "IF-MIB", "IP-MIB", "LLDP-MIB", "BRIDGE-MIB", "ENTITY-MIB", "HOST-RESOURCES-MIB"];
    }

    private sealed class ModuleLocation(FathomContext context, IFathomTargetNode node, MibModule module) : Location(module.Name, true)
    {
        public override object Item() => module;
        public override IEnumerable<Location> Children()
        {
            foreach (MibNode table in module.Where(n => n.Kind is MibNodeKind.Table)) yield return new TableLocation(context, node, table);
            foreach (MibNode scalar in module.Where(n => n.Kind is MibNodeKind.Scalar && n.Access is not SmiAccess.NotAccessible)) yield return new ScalarLocation(context, node, scalar);
        }
    }

    private sealed class TableLocation(FathomContext context, IFathomTargetNode node, MibNode table) : Location(table.Name, true)
    {
        public override object Item() => table;
        public override IEnumerable<Location> Children()
            => node.TableAsync(table.Name, context.Mib).AsTask().GetAwaiter().GetResult().Select(row => new RowLocation(row));
    }

    private sealed class RowLocation(SnmpRow row) : Location(row.Index.ToString(), false)
    {
        public override object Item() => row;
    }

    private sealed class ScalarLocation(FathomContext context, IFathomTargetNode node, MibNode scalar) : Location(scalar.Name, false)
    {
        public override object Item()
        {
            foreach (SnmpVariableSample sample in node.GetAsync([new SnmpObjectReference($"{scalar.Name}.0", scalar.Oid.Append(0))]).ToBlockingEnumerable())
                return SnmpSampleView.From(sample, context.Mib);
            return scalar;
        }
    }

    private sealed class NeighborsLocation(FathomContext context, IFathomTargetNode node) : Location("neighbors", true)
    {
        public override object Item() => node.NeighborsAsync().AsTask().GetAwaiter().GetResult();
        public override IEnumerable<Location> Children()
        {
            foreach (SnmpNeighbor neighbor in node.NeighborsAsync().AsTask().GetAwaiter().GetResult())
            {
                string name = neighbor.SystemName is { Length: > 0 } known ? known : neighbor.ChassisId;
                // A neighbour is a leaf that links: its Path is the one place the device is in the tree, when it is.
                yield return new NeighborLocation(name, neighbor, context.Environments.TryGet(name, out IFathomTargetNode? found) ? PathOf(found) : null);
            }
        }
    }

    private sealed class NeighborLocation(string name, SnmpNeighbor neighbor, string? path) : Location(name, false)
    {
        public override object Item() => Linked(neighbor, path);
    }

    private sealed class ArpLocation(FathomContext context, IFathomTargetNode node) : Location("arp", true)
    {
        public override object Item() => SnmpArp.Entries(node, CancellationToken.None);
        public override IEnumerable<Location> Children()
            => SnmpArp.Entries(node, CancellationToken.None).Select(entry => new ArpEntryLocation(context, entry));
    }

    private sealed class ArpEntryLocation(FathomContext context, PSObject entry) : Location(entry.Properties["Address"].Value?.ToString() ?? "?", false)
    {
        public override object Item()
        {
            // An address that is a device in the tree links to it, the way a neighbour does.
            string address = entry.Properties["Address"].Value?.ToString() ?? string.Empty;
            IFathomTargetNode? known = context.Environments.Targets
                .FirstOrDefault(node => node.Target.TryGetResolvedEndPoint(out System.Net.IPEndPoint? at) && at.Address.ToString() == address);
            entry.Properties.Add(new PSNoteProperty("Path", known is null ? null : PathOf(known)));
            return entry;
        }
    }

    /// <summary>The one path a device has: where it is in the tree.</summary>
    private static string PathOf(IFathomTargetNode node)
        => "Fathom:" + Separator + (node is FathomTargetNode composed ? composed.Path.Replace('.', Separator) : node.Target.Name);

    private static PSObject Linked(SnmpNeighbor neighbor, string? path)
    {
        var item = new PSObject(neighbor);
        item.Properties.Add(new PSNoteProperty("Path", path));
        return item;
    }
}
