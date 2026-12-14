// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// <b>The one configuration graph: the context, the access point.</b> A fluent verb writes it, a file binds to
/// it, and one composition root turns whichever wrote it into the tree — so the two faces cannot drift, because
/// there is no projection between two shapes to forget.
/// </summary>
/// <remarks>
/// <para>
/// <b>Three things sit under the root, and they answer three different questions.</b>
/// <see cref="Environments"/> is the tree: where a device is, and how it is reached — an address space with
/// its own sockets, scopes beneath it that narrow the reach words, targets at the leaves. Nearest wins.
/// <see cref="Watches"/> is the ask: what to collect and how often, each a data collection rule that is in force
/// wherever it is assigned or wherever its <c>Where</c> selects. <see cref="Policies"/> is enforcement: a
/// condition and an effect, in force wherever assigned, applied over whatever a row said. Beside them are the
/// things that belong to the process rather than to a device: the USM users, the MIB corpus, the sockets, the
/// channel profiles, the receivers and the agents.
/// </para>
/// <para>
/// <b>Nothing lists the sections.</b> The root's section properties are checked against the
/// <see cref="OptionsSectionAttribute"/> each options type carries (<c>FA1002</c>), so declaring an options
/// type <i>is</i> declaring its key. The public/internal rule: a member a <i>file</i> can carry is public; a
/// payload only <i>code</i> can hand over — a policy's lambda, a channel decorator — is internal. So the public
/// leaves of this graph are exactly the configuration keys.
/// </para>
/// </remarks>
public sealed partial class FathomConfiguration
{
    /// <inheritdoc cref="SnmpExchangeOptions"/>
    public SnmpExchangeOptions? Exchange { get; set; }

    /// <summary>The logging policy for everything the context does; a level beneath says otherwise for its subtree.</summary>
    public FathomLoggingOptions? Logging { get; set; }

    // ── the sections ───────────────────────────────────────────────────────────────────────────────
    //
    // Written by hand, and that is a constraint rather than a choice: Roslyn source generators all run
    // against the same input compilation and cannot see one another's output, so the framework's
    // configuration binding generator would never see a property THIS repo's generator emitted -- the key
    // would exist in the type system and bind to nothing, silently.
    //
    // The rule survives anyway. FA1002 fails the build when an [OptionsSection] type has no property here,
    // so a section still cannot be forgotten; it is a diagnostic instead of an emission. Everything that
    // nothing else has to see -- the section enum, the keys, the composition order -- is still generated.

    /// <inheritdoc cref="SnmpSecurityOptions"/>
    public SnmpSecurityOptions? Security { get; set; }

    /// <inheritdoc cref="SnmpMibOptions"/>
    public SnmpMibOptions? Mibs { get; set; }

    /// <inheritdoc cref="SnmpIdentifyOptions"/>
    public SnmpIdentifyOptions? Identify { get; set; }

    /// <inheritdoc cref="FathomPolicyOptions"/>
    public IDictionary<string, FathomPolicyOptions> Policies { get; } = new Dictionary<string, FathomPolicyOptions>(StringComparer.OrdinalIgnoreCase);

    /// <inheritdoc cref="FathomEnvironmentOptions"/>
    public IDictionary<string, FathomEnvironmentOptions> Environments { get; } = new Dictionary<string, FathomEnvironmentOptions>(StringComparer.OrdinalIgnoreCase);

    /// <inheritdoc cref="SnmpChannelProfileOptions"/>
    public IDictionary<string, SnmpChannelProfileOptions> Channels { get; } = new Dictionary<string, SnmpChannelProfileOptions>(StringComparer.OrdinalIgnoreCase);

    /// <inheritdoc cref="SnmpReceiverOptions"/>
    public IDictionary<string, SnmpReceiverOptions> Receivers { get; } = new Dictionary<string, SnmpReceiverOptions>(StringComparer.OrdinalIgnoreCase);

    /// <inheritdoc cref="SnmpAgentOptions"/>
    public IDictionary<string, SnmpAgentOptions> Agents { get; } = new Dictionary<string, SnmpAgentOptions>(StringComparer.OrdinalIgnoreCase);

    /// <inheritdoc cref="FathomWatchOptions"/>
    public IDictionary<string, FathomWatchOptions> Watches { get; } = new Dictionary<string, FathomWatchOptions>(StringComparer.OrdinalIgnoreCase);

    /// <inheritdoc cref="FathomSinkOptions"/>
    public IDictionary<string, FathomSinkOptions> Sinks { get; } = new Dictionary<string, FathomSinkOptions>(StringComparer.OrdinalIgnoreCase);

    /// <inheritdoc cref="FathomApiOptions"/>
    public FathomApiOptions? Api { get; set; }

    /// <summary>What wraps every channel this context mints.</summary>
    internal List<Func<ISnmpChannel, ISnmpChannel>> ChannelDecorators { get; } = [];

    /// <summary>
    /// <b>The sections parts beyond the core read</b> — <c>Store</c>, <c>AgentX</c>, any a part claims with
    /// <c>AddFathomSection</c> — held as the configuration said them and written beside the core's keys, so the one object
    /// carries the whole configuration: a file read into it, a hashtable cast to it and a fluent chain that wrote it leave
    /// by every exit (<see cref="ToDictionary"/>, a context, an export) with those sections still in them. Internal, and
    /// extension data rather than a key: the core does not know the parts' types, so a part reads its section with
    /// <see cref="FathomConfigurationExtensions.GetSection"/> and writes it with <c>WithSection</c>. A field, because the
    /// configuration binder's generator walks every property of the type it binds, internal ones included, and has no
    /// binding for JSON; the JSON contract, which writes it, reads fields it is told to.
    /// </summary>
    [System.Text.Json.Serialization.JsonExtensionData]
    [System.Text.Json.Serialization.JsonInclude]
    internal Dictionary<string, System.Text.Json.JsonElement>? Parts;

    /// <summary>A part's section as this configuration holds it, as a tree of its own; <see langword="null"/> when it holds none.</summary>
    internal System.Text.Json.Nodes.JsonNode? Part(string name)
        => Parts is not null && Parts.TryGetValue(name, out System.Text.Json.JsonElement held) ? System.Text.Json.Nodes.JsonNode.Parse(held.GetRawText()) : null;
}

/// <summary>
/// A module handed over as text in code. A named type rather than a tuple: the configuration binding
/// generator emits code it cannot compile for a tuple-typed member, even an internal one.
/// </summary>
/// <param name="Name">What to call it if the text does not name itself.</param>
/// <param name="Text">The module's contents.</param>
internal sealed record SnmpInlineModule(string Name, string Text);

/// <summary>
/// <b>When the tree asks its devices what they are.</b> Declared, the host identifies every device when it
/// starts (<c>sysObjectID</c>, <c>sysORTable</c>) and follows every neighbour source (<c>Discover: lldp://…</c>, <c>ospf://…</c>, <c>bgp://…</c>, <c>isis://…</c>) that many hops
/// out, then again on <see cref="Every"/> when one is given — the only times those reads happen. A query
/// never sends them; a policy's <c>Implements(...)</c> reads what the last pass recorded on the target.
/// </summary>
[OptionsSection("identify", FathomOptionsCardinality.One, Order = 25)]
public sealed class SnmpIdentifyOptions
{
    /// <summary>How often to ask again, so a device whose firmware changed is seen; once, at start, when unset.</summary>
    public TimeSpan? Every { get; set; }

    /// <summary>How many hops out an exploration follows from each neighbour source's seed; one by default.</summary>
    [System.ComponentModel.DataAnnotations.Range(1, 16, ErrorMessage = "Identify:Hops must be between 1 and 16")]
    public int Hops { get; set; } = 1;
}

/// <summary>
/// <b>The context over HTTP.</b> Declared, <c>MapFathom()</c> in an ASP.NET Core host puts the control plane at
/// <see cref="Path"/> — the configuration to read and, when <see cref="Writable"/>, to write; the tree to browse and
/// read through; identify and explore to call — and the data plane as one stream of server-sent events. The
/// plan says where its API is, so the same file drives the SDK, PowerShell, the CLI and the web.
/// </summary>
[OptionsSection("api", FathomOptionsCardinality.One, Order = 160)]
public sealed class FathomApiOptions
{
    /// <summary>Where the routes are mounted; <c>/snmp</c> by default.</summary>
    public string Path { get; set; } = "/snmp";

    /// <summary>Whether <c>PUT /configuration/{key}</c> writes the configuration; off by default, so a plan is read-only over the wire unless it says otherwise.</summary>
    public bool Writable { get; set; }

    /// <summary>Whether <c>GET /plane</c> streams the data plane and <c>GET /plane/status</c> reports it; on by default.</summary>
    public bool Plane { get; set; } = true;

    /// <summary>
    /// The ASP.NET Core authorization policy the routes that send SNMP or write the configuration require — a read
    /// through a target, a table, <c>POST /identify</c>, <c>POST /explore</c>, <c>PUT /configuration</c>; the host's
    /// default policy (an authenticated user) when unset.
    /// </summary>
    public string? AuthorizationPolicy { get; set; }

    /// <summary>
    /// Serve those routes to anyone, without authorization: a lab on loopback. Off by default — the routes
    /// that cause network traffic are authorized unless the configuration says otherwise.
    /// </summary>
    public bool AllowAnonymous { get; set; }
}

/// <summary>Where MIB modules come from.</summary>
[OptionsSection("mibs", FathomOptionsCardinality.One, Order = 20)]
public sealed class SnmpMibOptions
{
    /// <summary>Directories of <c>.mib</c> files to import at startup.</summary>
    public IList<string> Directories { get; } = [];

    /// <summary>Individual module files to import.</summary>
    public IList<string> Modules { get; } = [];

    /// <summary>
    /// Compiled MIB assemblies to load as types, by path — an assembly beside its signed manifest, or a cache entry's
    /// directory. Only what this names, or what Fathom compiled from <see cref="Modules"/> and <see cref="Directories"/>
    /// into its own cache, is ever loaded; every one must verify under this machine's or this user's signing key.
    /// <c>Import-SnmpMib</c> writes the assembly it compiled here.
    /// </summary>
    public IList<string> Assemblies { get; } = [];

    /// <summary>
    /// Public keys, besides this machine's and this user's, that an assembly <see cref="Assemblies"/> names may be
    /// signed with: PEM text (<c>-----BEGIN PUBLIC KEY-----</c>) or the path of a PEM or DER file. For MIB assemblies
    /// built once and shipped -- by CI, by a vendor -- with <c>fathom mib build</c>. Such an assembly is vouched for by
    /// its signer, so the MIB text it was built from need not be on this machine; its own hash and the Fathom version
    /// it was built for are still checked. Removing a key revokes everything it signed.
    /// </summary>
    public IList<string> TrustedKeys { get; } = [];

    /// <summary>
    /// Whether a host with a MIB compiler (the PowerShell module, the CLI, or <c>AddSnmpMibCompiler()</c>) compiles
    /// the MIB text <see cref="Modules"/> and <see cref="Directories"/> name into the user's cache at start, when an
    /// entry is missing or stale, so the modules are types as well as names. On by default; a host without a
    /// compiler loads what is already compiled and current.
    /// </summary>
    public bool Compile { get; set; } = true;

    /// <summary>
    /// Whether the corpus follows its directories and files: a module written, changed or removed re-imports
    /// the corpus and re-composes the tree over the new names. On by default.
    /// </summary>
    public bool Follow { get; set; } = true;

    /// <summary>How long the files must be quiet before a change is taken, so a burst of writes imports once.</summary>
    public TimeSpan Settle { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Whether net-snmp's MIB directories are searched too, as <c>snmpwalk</c> searches them: <c>MIBDIRS</c> when it is
    /// set (a leading <c>+</c> adds to the defaults), else <c>~/.snmp/mibs</c>, <c>/usr/local/share/snmp/mibs</c> and
    /// <c>/usr/share/snmp/mibs</c> -- those that exist. Off by default. Their MIB text is read as names and, with a
    /// compiler, compiled by Fathom into its own signed cache; nothing in them is ever loaded as code.
    /// </summary>
    public bool NetSnmpDirectories { get; set; }

    /// <summary>The directories the corpus is read from: <see cref="Directories"/>, then net-snmp's when <see cref="NetSnmpDirectories"/> is on.</summary>
    public IReadOnlyList<string> Searched()
        => NetSnmpDirectories ? [.. Directories, .. MibDirectoryLoader.NetSnmpDirectories().Where(found => !Directories.Contains(found, StringComparer.Ordinal))] : [.. Directories];

    /// <summary>
    /// Modules handed over as text in code. Internal because a payload only code can supply is not a
    /// configuration key — but it is still recorded on the graph, so one composition root builds the corpus
    /// however it was declared (CONVENTIONS §2a).
    /// </summary>
    internal List<SnmpInlineModule> Inline { get; } = [];

    /// <summary>Shaping handed over in code, which a configuration cannot carry.</summary>
    internal List<Func<SnmpMib, SnmpMib>> Configure { get; } = [];
}

/// <summary>
/// <b>An environment: an address space, and how it is reached.</b> The top of one tree — a customer, a VRF, a
/// site behind its own management network — holding the scopes and targets beneath it, the reach words they
/// inherit, and, when it needs them, sockets of its own. Two environments may both hold <c>10.0.0.1</c>; a
/// target's identity is its environment and its address.
/// </summary>
/// <remarks>
/// <para>
/// A scope narrows the reach words within an address space; it never changes the address space. That is the
/// line between the two nouns: an environment is where addresses mean something, a scope is where the same
/// credential, timeouts and maintenance apply.
/// </para>
/// <para>
/// Every word here cascades to the targets beneath, nearest wins — the community, the user, the timeouts, the
/// cadence a watch without one falls back to. <see cref="IFathomScopeWords.Policies"/> and
/// <see cref="IFathomScopeWords.Watches"/> assign definitions declared at the root; they are in force for
/// everything beneath this node.
/// </para>
/// </remarks>
[OptionsSection("environments", FathomOptionsCardinality.Named, Order = 40)]
public sealed class FathomEnvironmentOptions : IFathomScopeWords, IFathomNamedOptions
{
    /// <inheritdoc/>
    public string? Name { get; set; }

    /// <inheritdoc/>
    public TimeSpan? Interval { get; set; }

    /// <inheritdoc/>
    public TimeSpan? Timeout { get; set; }

    /// <inheritdoc/>
    [Range(0, 16)]
    public int? Retries { get; set; }

    /// <inheritdoc/>
    [Range(1, int.MaxValue)]
    public int? MaxRepetitions { get; set; }

    /// <inheritdoc/>
    public TimeSpan? Stagger { get; set; }

    /// <inheritdoc/>
    [ValidateObjectMembers]
    public FathomBreakerOptions? Breaker { get; set; }

    /// <inheritdoc/>
    public TimeSpan? Deadline { get; set; }

    /// <inheritdoc/>
    [Range(1, int.MaxValue)]
    public int? InFlight { get; set; }

    /// <inheritdoc/>
    [Range(0.001, 1_000_000)]
    public double? Rate { get; set; }

    /// <inheritdoc/>
    [Secret]
    public string? Community { get; set; }

    /// <inheritdoc/>
    public SnmpVersion? Version { get; set; }

    /// <inheritdoc/>
    public string? User { get; set; }

    /// <summary>
    /// This environment's own sockets, when its address space needs them: bound to the address that reaches
    /// it (<c>Bind: 10.200.1.5</c>), sized for it. Unset, the environment shares the context's one socket set.
    /// </summary>
    public SnmpExchangeOptions? Exchange { get; set; }

    /// <inheritdoc/>
    public FathomLoggingOptions? Logging { get; set; }

    /// <inheritdoc/>
    public IDictionary<string, FathomScopeOptions> Scopes { get; } = new Dictionary<string, FathomScopeOptions>(StringComparer.OrdinalIgnoreCase);

    /// <inheritdoc/>
    public IList<SnmpTargetOptions> Targets { get; } = [];

    /// <inheritdoc/>
    public IList<SnmpVariableOptions> Variables { get; } = [];

    /// <inheritdoc/>
    public FathomDiscoverOptions? Discover { get; set; }

    /// <inheritdoc/>
    public IList<string> Policies { get; } = [];

    /// <inheritdoc/>
    public IList<string> Watches { get; } = [];

    /// <inheritdoc/>
    public IList<string> Exempt { get; } = [];
}

/// <summary>
/// <b>A scope: a place in an environment where the same reach applies.</b> A site, a building, a wiring
/// closet — nested because reach nests: the words it states cascade to the scopes and targets beneath it and
/// the nearest wins, and a policy or a watch assigned here is in force beneath it.
/// </summary>
public sealed class FathomScopeOptions : IFathomScopeWords, IFathomNamedOptions
{
    /// <inheritdoc/>
    public string? Name { get; set; }

    /// <inheritdoc/>
    public TimeSpan? Interval { get; set; }

    /// <inheritdoc/>
    public TimeSpan? Timeout { get; set; }

    /// <inheritdoc/>
    [Range(0, 16)]
    public int? Retries { get; set; }

    /// <inheritdoc/>
    [Range(1, int.MaxValue)]
    public int? MaxRepetitions { get; set; }

    /// <inheritdoc/>
    public TimeSpan? Stagger { get; set; }

    /// <inheritdoc/>
    [ValidateObjectMembers]
    public FathomBreakerOptions? Breaker { get; set; }

    /// <inheritdoc/>
    public TimeSpan? Deadline { get; set; }

    /// <inheritdoc/>
    [Range(1, int.MaxValue)]
    public int? InFlight { get; set; }

    /// <inheritdoc/>
    [Range(0.001, 1_000_000)]
    public double? Rate { get; set; }

    /// <inheritdoc/>
    [Secret]
    public string? Community { get; set; }

    /// <inheritdoc/>
    public SnmpVersion? Version { get; set; }

    /// <inheritdoc/>
    public string? User { get; set; }

    /// <inheritdoc/>
    public FathomLoggingOptions? Logging { get; set; }

    /// <inheritdoc/>
    public IDictionary<string, FathomScopeOptions> Scopes { get; } = new Dictionary<string, FathomScopeOptions>(StringComparer.OrdinalIgnoreCase);

    /// <inheritdoc/>
    public IList<SnmpTargetOptions> Targets { get; } = [];

    /// <inheritdoc/>
    public IList<SnmpVariableOptions> Variables { get; } = [];

    /// <inheritdoc/>
    public FathomDiscoverOptions? Discover { get; set; }

    /// <inheritdoc/>
    public IList<string> Policies { get; } = [];

    /// <inheritdoc/>
    public IList<string> Watches { get; } = [];

    /// <inheritdoc/>
    public IList<string> Exempt { get; } = [];
}

/// <summary>
/// <b>Where a scope's targets come from, when it does not list them.</b> A service name the framework's service
/// discovery resolves — <c>snmp://switches</c> through the <c>Services:</c> section of configuration
/// (<c>Services:switches:snmp: [10.0.0.1, 10.0.0.2:1161]</c>), a network to sweep (<c>10.0.0.0/24</c>), the
/// cables out of a seed (<c>lldp://core-1</c>), the routers a seed routes with (<c>ospf://core-1</c>,
/// <c>bgp://core-1</c>, <c>isis://core-1</c>), or a bare hostname as one target — and the words every
/// discovered target is spoken to with. Followed: a target that appears at the source appears in the scope,
/// and one that leaves, leaves.
/// </summary>
public sealed class FathomDiscoverOptions
{
    /// <summary>The service to resolve: <c>snmp://switches</c>, <c>switches</c>, or a hostname.</summary>
    [Required(AllowEmptyStrings = false, ErrorMessage = "Discover needs a Service")]
    public string Service { get; set; } = string.Empty;

    /// <summary>
    /// <b>The networks this source may discover into</b> — <c>Networks: [10.0.0.0/8, 192.168.0.0/16]</c>, in CIDR
    /// notation, the way <c>Agents:Communities</c> names one. A discovered address in none of them does not
    /// become a target. <b>A neighbour source (<c>lldp://</c>, <c>ospf://</c>, <c>bgp://</c>, <c>isis://</c>) must name at least one</b>, and
    /// <c>Networks: [0.0.0.0/0, ::/0]</c> is how a configuration says "every address there is" — out loud, on
    /// purpose. Both prefixes, because membership is per family:
    /// <see cref="System.Net.IPNetwork.Contains(System.Net.IPAddress)"/> answers <see langword="false"/> across
    /// families, so <c>0.0.0.0/0</c> alone leaves out a neighbour that advertises only an IPv6 management
    /// address — which an exploration takes when that is all the neighbour gives.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Every other source states its own extent: a sweep is a prefix, refused wider than
    /// <see cref="SnmpNetworkEndpoints.NarrowestPrefix"/>; the <c>Services:</c> section is a list somebody wrote;
    /// a hostname is one device. A neighbour source states nothing — <c>lldp://</c> and the routing schemes follow whatever a device
    /// advertises, and a neighbour may advertise an address in somebody else's space: a provider's edge, a
    /// handset, somebody's lab. <c>Identify:Hops</c> bounds how far out an exploration walks and never how wide,
    /// so a seed in a well-connected estate reaches as far as the estate speaks LLDP.
    /// </para>
    /// <para>
    /// Hence required rather than defaulted, and required rather than capped. A default would be a guess at
    /// somebody's estate; a cap would be a number nobody chose, turning "scan the estate" into "scan some of the
    /// estate" without saying which part. A configuration that must name its networks is predictable — what it
    /// scans is what it says — and scanning everything stays possible, as something a configuration asks for.
    /// <see cref="System.Net.IPNetwork.Contains(System.Net.IPAddress)"/> is the entire test; nothing here parses
    /// an address itself.
    /// </para>
    /// </remarks>
    public IList<string> Networks { get; } = [];

    /// <summary>Which protocol version every discovered target speaks.</summary>
    public SnmpVersion? Version { get; set; }

    /// <summary>The community string, for v1 and v2c.</summary>
    [Secret]
    public string? Community { get; set; }

    /// <summary>The USM user, for v3.</summary>
    public string? User { get; set; }

    /// <summary>
    /// What every device this finds is, in words this configuration chose — <c>Tags: { source: sweep, site: branch }</c>.
    /// The labels land on each discovered target, which is what makes a swept range selectable afterwards
    /// without anyone naming a single one of its addresses.
    /// </summary>
    public IDictionary<string, string> Tags { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>What is true of the conversation with every discovered target.</summary>
    [ValidateObjectMembers]
    public SnmpChannelOptions? Channel { get; set; }
}

/// <summary>One device: where it is, how to speak to it, what it is, and what to watch on it.</summary>
/// <remarks>
/// A row says the reach words every level above it says — the credential, and the wire words <c>Timeout</c>,
/// <c>Retries</c>, <c>Breaker</c>, <c>Deadline</c>, <c>InFlight</c>, <c>Rate</c> — with the same names, so a
/// word written at an environment or a scope can be written at the device too, and the nearest wins. Its
/// <see cref="Channel"/> block says the same wire words (and the port) as a section; a word is said in one of
/// the two places, and saying it in both is refused at start, naming both.
/// </remarks>
public sealed class SnmpTargetOptions : ISnmpReachWords
{
    /// <summary>Where it is: <c>host</c>, <c>host:port</c>, or <c>[::1]:161</c>.</summary>
    [Required(AllowEmptyStrings = false, ErrorMessage = "a target needs an Address")]
    public string Address { get; set; } = string.Empty;

    /// <summary>What an operator calls it; the address when this is not set.</summary>
    public string? Name { get; set; }

    /// <summary>Which protocol version.</summary>
    public SnmpVersion? Version { get; set; }

    /// <summary>The community string, for v1 and v2c.</summary>
    [Secret]
    public string? Community { get; set; }

    /// <summary>The USM user, for v3.</summary>
    public string? User { get; set; }

    /// <inheritdoc/>
    public TimeSpan? Timeout { get; set; }

    /// <inheritdoc/>
    [Range(0, 16)]
    public int? Retries { get; set; }

    /// <inheritdoc/>
    [Range(1, int.MaxValue)]
    public int? MaxRepetitions { get; set; }

    /// <inheritdoc/>
    [ValidateObjectMembers]
    public FathomBreakerOptions? Breaker { get; set; }

    /// <inheritdoc/>
    public TimeSpan? Deadline { get; set; }

    /// <inheritdoc/>
    [Range(1, int.MaxValue)]
    public int? InFlight { get; set; }

    /// <inheritdoc/>
    [Range(0.001, 1_000_000)]
    public double? Rate { get; set; }

    /// <summary>What is true of the conversation rather than of the device: the port, and the wire words as a section.</summary>
    public SnmpChannelOptions? Channel { get; set; }

    /// <summary>What to watch on this device, added to what the levels above it watch.</summary>
    public IList<SnmpVariableOptions> Variables { get; } = [];

    /// <summary>
    /// What this device is, in words this configuration chose — <c>Tags: { site: dc-a, role: core, poe: "" }</c>.
    /// Nothing reads them but a condition, which is the point: a label is how a fleet is divided without the
    /// options graph growing a property for every way anyone might want to divide it. Key/value, as Azure
    /// tags and Kubernetes labels are; a label with nothing beside its name is a key with an empty value.
    /// </summary>
    public IDictionary<string, string> Tags { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>This device's cadence, for a watch that names none of its own.</summary>
    public TimeSpan? Interval { get; set; }

    /// <summary>How wide to spread this device's own branches.</summary>
    public TimeSpan? Stagger { get; set; }

    /// <inheritdoc cref="FathomLoggingOptions"/>
    public FathomLoggingOptions? Logging { get; set; }

    /// <summary>The policies assigned to this device, by name.</summary>
    public IList<string> Policies { get; } = [];

    /// <summary>The watches assigned to this device, by name.</summary>
    public IList<string> Watches { get; } = [];

    /// <summary>The policies this device is exempt from, by name, whatever assigned them above.</summary>
    public IList<string> Exempt { get; } = [];
}

/// <summary>
/// The port and timeout settings for one IP — what is true of the conversation rather than of the device.
/// A nested type, so it needs no section attribute: its key is its property path.
/// </summary>
public sealed class SnmpChannelOptions : ISnmpWireWords
{
    /// <summary>Which port, when the address does not carry one.</summary>
    [Range(1, 65535)]
    public int? Port { get; set; }

    /// <inheritdoc/>
    public TimeSpan? Timeout { get; set; }

    /// <inheritdoc/>
    [Range(0, 16)]
    public int? Retries { get; set; }

    /// <inheritdoc/>
    [Range(1, int.MaxValue)]
    public int? MaxRepetitions { get; set; }

    /// <inheritdoc/>
    [ValidateObjectMembers]
    public FathomBreakerOptions? Breaker { get; set; }

    /// <inheritdoc/>
    public TimeSpan? Deadline { get; set; }

    /// <inheritdoc/>
    [Range(1, int.MaxValue)]
    public int? InFlight { get; set; }

    /// <inheritdoc/>
    [Range(0.001, 1_000_000)]
    public double? Rate { get; set; }
}

/// <summary>
/// <b>A circuit breaker, as a configuration says it — a word at a level, like <c>Interval</c>.</b> A device that has
/// stopped answering is not asked again for a while: when, over the sampling window, at least the minimum
/// number of exchanges ran and the failing share reached the ratio, the circuit opens for the break, and every
/// exchange in that time is refused at once as "not answering". At the environment it covers every target; at
/// a scope, a target's channel or a channel profile, that alone; the nearest level wins.
/// </summary>
public sealed class FathomBreakerOptions
{
    /// <summary>The share of failed exchanges that opens the circuit, between 0 and 1; one half by default.</summary>
    [Range(0.0, 1.0)]
    public double FailureRatio { get; set; } = 0.5;

    /// <summary>How many exchanges the window must hold before the ratio means anything; ten by default.</summary>
    [Range(2, int.MaxValue)]
    public int MinimumThroughput { get; set; } = 10;

    /// <summary>The window the ratio is measured over; thirty seconds by default.</summary>
    public TimeSpan SamplingDuration { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How long the circuit stays open before one exchange is let through to probe; thirty seconds by default.</summary>
    public TimeSpan BreakDuration { get; set; } = TimeSpan.FromSeconds(30);
}

/// <summary>
/// One branch of the OID tree to watch on a device, and its own cadence. A branch is the finest level a plan
/// reaches; it says how often, never how the wire behaves — that is the target's conversation, one channel
/// for every branch on it.
/// </summary>
public sealed class SnmpVariableOptions
{
    /// <summary>The branch: a MIB name (<c>ifTable</c>) or a dotted OID.</summary>
    [Required(AllowEmptyStrings = false, ErrorMessage = "a variable needs an OidPrefix")]
    public string OidPrefix { get; set; } = string.Empty;

    /// <summary>How often this branch polls, for a watch that names no cadence of its own.</summary>
    public TimeSpan? Interval { get; set; }

    /// <summary>How wide to spread this branch's first ticks.</summary>
    public TimeSpan? Stagger { get; set; }

    /// <inheritdoc cref="FathomLoggingOptions"/>
    public FathomLoggingOptions? Logging { get; set; }

    /// <summary>The policies assigned to this branch, by name; their cadence words land on it, and a denial drops it.</summary>
    public IList<string> Policies { get; } = [];

    /// <summary>The policies this branch is exempt from, by name.</summary>
    public IList<string> Exempt { get; } = [];
}

/// <summary>
/// A named channel profile — a target you can mint a channel for by name, without it being part of the
/// polled environment. Addressed by name, so the section is a map: a name means exactly one profile, and a
/// second declaration of one name continues configuring that row.
/// </summary>
[OptionsSection("channels", FathomOptionsCardinality.Named, Order = 80)]
public sealed class SnmpChannelProfileOptions : IFathomNamedOptions
{
    /// <summary>Where it is: <c>host</c>, <c>host:port</c>, or <c>[::1]:161</c>.</summary>
    [Required(AllowEmptyStrings = false, ErrorMessage = "a channel profile needs an Address")]
    public string Address { get; set; } = string.Empty;

    /// <summary>What to call it; the profile's key when this is not set.</summary>
    public string? Name { get; set; }

    /// <summary>Which protocol version.</summary>
    public SnmpVersion? Version { get; set; }

    /// <summary>The community string, for v1 and v2c.</summary>
    [Secret]
    public string? Community { get; set; }

    /// <summary>The USM user, for v3.</summary>
    public string? User { get; set; }

    /// <summary>What is true of the conversation rather than of the device.</summary>
    public SnmpChannelOptions? Channel { get; set; }

    /// <inheritdoc cref="FathomLoggingOptions"/>
    public FathomLoggingOptions? Logging { get; set; }

    /// <summary>
    /// What wraps this profile's channels. Internal because a decorator is a function, and a configuration cannot
    /// carry one — a file names them instead, and the name reaches a registered decorator.
    /// </summary>
    internal List<Func<IServiceProvider, ISnmpChannel, ISnmpChannel>> Decorators { get; } = [];
}

/// <summary>
/// Where inbound notifications are listened for. Addressed by name, so several ports can be watched at
/// once — a public one and a management one are two receivers, not a setting.
/// </summary>
[OptionsSection("receivers", FathomOptionsCardinality.Named, Order = 100)]
public sealed class SnmpReceiverOptions : IFathomNamedOptions
{
    /// <summary>Where to listen: <c>host</c>, <c>host:port</c>, or <c>[::]:162</c>. Port 162 by default.</summary>
    [Required(AllowEmptyStrings = false, ErrorMessage = "a receiver needs a Bind")]
    public string Bind { get; set; } = string.Empty;

    /// <summary>How many notifications may wait for the reader; unbounded by default.</summary>
    public int? Buffer { get; set; }

    /// <summary>What to do when the buffer is full. Waiting is lossless and the default.</summary>
    public System.Threading.Channels.BoundedChannelFullMode WhenFull { get; set; }
        = System.Threading.Channels.BoundedChannelFullMode.Wait;

    /// <summary>
    /// This receiver's engine identity, as hex — the engine a v3 inform is addressed to and its sender
    /// discovers. A v3 trap needs none (its sender is authoritative). Unset, and with no
    /// <see cref="EngineIdFile"/>, an identity is minted for the process: informs are still answered, and their
    /// senders re-discover after a restart. Set, its starts are counted (snmpEngineBoots, RFC 3414 §2.2) in
    /// <see cref="EngineIdFile"/> when that is given too, and otherwise in the engine's own file under the
    /// process's state directory.
    /// </summary>
    public string? EngineId { get; set; }

    /// <summary>
    /// Where an engine identity is kept across restarts: alone, one minted there once with its count of
    /// starts, for a receiver with no fixed one to give; beside <see cref="EngineId"/>, that identity's count.
    /// </summary>
    public string? EngineIdFile { get; set; }

    /// <summary>The IANA Private Enterprise Number an identity is minted under; the documentation's 99999 when unset.</summary>
    public uint? Enterprise { get; set; }
}

/// <summary>
/// The USM users a v3 target may authenticate as. Ordered first in composition, because a target that
/// names a user needs that user to exist before it is built.
/// </summary>
[OptionsSection("security", FathomOptionsCardinality.One, Order = 10)]
public sealed class SnmpSecurityOptions
{
    /// <summary>The users, by name.</summary>
    public IList<SnmpUserOptions> Users { get; } = [];
}

/// <summary>One USM user: who to authenticate as, and with what.</summary>
/// <remarks>
/// The passphrases are <see cref="SecretAttribute">secrets</see>: they are sealed the moment they leave this
/// row and never held as strings. A deployment that would rather not put them in a file at all registers an
/// <see cref="IUsmUserStore"/> instead — <c>UsmUsers.FromDirectory</c>, <c>UsmUsers.FromSystemdCredentials</c>,
/// <c>KeyringUsmUserStore</c> — and the rest of the graph is unchanged.
/// </remarks>
public sealed class SnmpUserOptions
{
    /// <summary>The USM user name.</summary>
    [Required(AllowEmptyStrings = false, ErrorMessage = "a USM user needs a Name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>The authentication protocol; <c>None</c> for noAuthNoPriv.</summary>
    public AuthProtocol Auth { get; set; } = AuthProtocol.None;

    /// <summary>The authentication passphrase.</summary>
    [Secret]
    public string? AuthPassword { get; set; }

    /// <summary>
    /// The authentication key as hex, instead of the passphrase — RFC 3414 §2.6's Ku. A secret store that
    /// holds this holds something that talks SNMP as this user, and not a passphrase a person may have reused.
    /// </summary>
    [Secret]
    public string? AuthKey { get; set; }

    /// <summary>The privacy protocol; <c>None</c> for authNoPriv.</summary>
    public PrivProtocol Priv { get; set; } = PrivProtocol.None;

    /// <summary>The privacy passphrase.</summary>
    [Secret]
    public string? PrivPassword { get; set; }

    /// <summary>The privacy key as hex, instead of the passphrase.</summary>
    [Secret]
    public string? PrivKey { get; set; }
}

/// <summary>
/// An agent this process serves. Addressed by name, so several are ordinary: a simulator on one port and a
/// proxy on another are two agents, not a setting.
/// </summary>
[OptionsSection("agents", FathomOptionsCardinality.Named, Order = 120)]
public sealed class SnmpAgentOptions : IFathomNamedOptions
{
    /// <summary>Where to listen: <c>host</c>, <c>host:port</c>, or <c>[::]:161</c>. Port 161 by default.</summary>
    [Required(AllowEmptyStrings = false, ErrorMessage = "an agent needs a Bind")]
    public string Bind { get; set; } = string.Empty;

    /// <summary>Who may read it; anyone when this is not set.</summary>
    [Secret]
    public string? Community { get; set; }

    /// <summary>
    /// Who may write it, and read it — net-snmp's <c>rwcommunity</c>. No community writes when this is not
    /// set; the read <see cref="Community"/> never does. Like <see cref="Community"/>, it is the word for a request
    /// from no network <see cref="Communities"/> or <see cref="WriteCommunities"/> lists: a listed network writes
    /// only with its own entry in <see cref="WriteCommunities"/>.
    /// </summary>
    [Secret]
    public string? WriteCommunity { get; set; }

    /// <summary>
    /// A write community per source network, in CIDR notation (<c>10.0.0.0/8: ops-rw</c>) — net-snmp's
    /// <c>rwcommunity ops-rw 10.0.0.0/8</c>. A request from a network <see cref="Communities"/> or this map lists
    /// (the longest prefix across both) writes only with that network's entry here; one from no listed network
    /// is left to <see cref="WriteCommunity"/>.
    /// </summary>
    [Secret]
    public IDictionary<string, string> WriteCommunities { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>
    /// The USM users whose SET it applies — net-snmp's <c>rwuser</c>, by the names the security section gives
    /// them. Every other user the engine serves reads and is refused a write.
    /// </summary>
    public IList<string> WriteUsers { get; } = [];

    /// <summary>
    /// What it serves, as a file: a recording (<c>.snmprec</c>, as <c>fathom snapshot</c> writes one) or a variable set
    /// saved as JSON (<see cref="SnmpVariableSet.ToJson"/>), by its extension (<see cref="SnmpVariableSet.Load"/>) — a
    /// capture served as a simulator. Relative to the working directory. Code supplies anything richer
    /// (<c>AddSnmpAgent</c>); an agent is given one or the other.
    /// </summary>
    public string? Serves { get; set; }

    /// <summary>How many requests it may handle at once.</summary>
    [Range(1, 4096)]
    public int? Concurrency { get; set; }

    /// <summary>
    /// This engine's identity, as hex (<c>0x80001f8804…</c>) — what a v3 client discovers and localises every
    /// credential against. It must be stable across restarts, or every client re-discovers and every localised
    /// key is thrown away; give this, or <see cref="EngineIdFile"/>, to serve v3. Its starts are counted
    /// (snmpEngineBoots, RFC 3414 §2.2, which replay protection rests on) in <see cref="EngineIdFile"/> when
    /// that is given too, and otherwise in the engine's own file under the process's state directory; an
    /// agent that cannot keep the count is refused when it binds.
    /// </summary>
    public string? EngineId { get; set; }

    /// <summary>
    /// Where an engine identity is kept across restarts: alone, one minted there once with its count of
    /// starts, for an agent with no fixed one to give; beside <see cref="EngineId"/>, that identity's count.
    /// </summary>
    public string? EngineIdFile { get; set; }

    /// <summary>The IANA Private Enterprise Number an identity is minted under; the documentation's 99999 when unset.</summary>
    public uint? Enterprise { get; set; }

    /// <summary>
    /// A community per source network, in CIDR notation (<c>10.0.0.0/8: ops</c>): a request from a listed
    /// network must carry that network's community; the longest prefix wins; a request from no listed
    /// network is left to <see cref="Community"/>.
    /// </summary>
    [Secret]
    public IDictionary<string, string> Communities { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>
    /// What it serves when code supplies it, and what wraps it. Internal because a live agent and its
    /// decorators are things only code can hand over; a configuration says <see cref="Serves"/> instead.
    /// </summary>
    internal Func<IServiceProvider, ISnmpAgent>? Agent { get; set; }

    // What wraps it, in registration order -- ISnmpAgentBuilder.AddDecorator and AddVacm. Code, so internal, like Agent.
    internal List<Func<IServiceProvider, ISnmpAgent, ISnmpAgent>> Decorators { get; } = [];
}

/// <summary>
/// <b>A watch: what to collect, and how often — a data collection rule.</b> Declared once, by name, and in
/// force wherever it is assigned (<c>Watches: [system]</c> on an environment, a scope or a target), wherever
/// its <see cref="Where"/> selects, and wherever a policy appends it. A watch assigned nowhere and selecting
/// nothing is in force everywhere, which is what a watch called <c>system</c> usually means.
/// </summary>
/// <remarks>
/// <para>
/// <b>Its cadence is the item's, and the item's wins.</b> A watch that names an <see cref="Interval"/> polls at
/// it wherever it is in force — the tree's cadence words are the default for a watch that names none, exactly
/// as a device's polling interval is the default for a sensor that has no word of its own. A policy's
/// cadence, being enforcement, beats both.
/// </para>
/// <para>
/// One poll, however many consumers: every watch the configuration declares becomes a leaf of the one
/// <see cref="FathomDataPlane"/> the container hands out, and a cmdlet, a store, a detector and an exporter all
/// enumerate that.
/// </para>
/// </remarks>
[OptionsSection("watches", FathomOptionsCardinality.Named, Order = 140)]
public sealed class FathomWatchOptions : IFathomNamedOptions
{
    /// <summary>The objects to poll, by name or OID: <c>sysUpTime.0</c>, <c>ifInOctets.1</c>, <c>1.3.6.1.2.1.1.5.0</c>.</summary>
    public IList<string> Objects { get; } = [];

    /// <summary>How often; unset, the tree's cadence words apply, and one minute when none of them speaks.</summary>
    public TimeSpan? Interval { get; set; }

    /// <summary>How wide to spread this watch's first ticks across the targets it reaches.</summary>
    public TimeSpan? Stagger { get; set; }

    /// <summary>
    /// Which targets this watch collects from, wherever the tree put them, as a predicate over the target —
    /// <c>Tag("role") == "core"</c> — in the grammar a policy's <c>When</c> is written in. Beside an
    /// assignment, not instead of it: the watch is in force where either says so.
    /// </summary>
    public string? Where { get; set; }

    // The same selection handed over as CODE (.Where(t => ...)); what a file spells as Where. ANDed with it.
    internal Func<SnmpTarget, bool>? Rule { get; set; }

    /// <summary>
    /// The rules on the data: when a sample this watch collects says this, log that. Applied once per sample by
    /// the plane, with the sample's full provenance, under <c>Fathom.Rules</c>.
    /// </summary>
    public IList<FathomLogRuleOptions> Rules { get; } = [];
}

/// <summary>
/// <b>A logging policy, as a configuration says it — a word at a level, like <c>Interval</c>.</b> Operational
/// logging: what the engine says about itself, at what level, to which provider. At the context it is
/// context-wide; at an environment, a scope, a target, a branch or a named channel it is that thing alone; and
/// the nearest level wins, because it becomes a filter rule on the longer category prefix. Rules on the
/// <i>data</i> are the data plane's, under a watch (<see cref="FathomWatchOptions.Rules"/>).
/// </summary>
/// <example>
/// <code language="yaml">
/// Logging:
///   Level: Debug                # everything under this node at Debug, on every provider
///   Kinds:
///     Wire: Trace               # the datagrams, PDUs and varbinds under this node
///   Providers:
///     Console: Warning          # "log this from here to there": a provider alias, at its own level
///     File: Trace
/// </code>
/// </example>
public sealed class FathomLoggingOptions
{
    /// <summary>The level every kind under this node logs at, on every provider.</summary>
    public Microsoft.Extensions.Logging.LogLevel? Level { get; set; }

    /// <summary>A level per kind (<see cref="FathomLogKind"/>: Reads, Polls, Wire, Rules) under this node.</summary>
    public IDictionary<string, Microsoft.Extensions.Logging.LogLevel> Kinds { get; } = new Dictionary<string, Microsoft.Extensions.Logging.LogLevel>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Hold everything under this node at this level and below in the host's log buffer instead of emitting
    /// it, until a poll beneath fails; nothing is held when unset. The host adds the buffer
    /// (<c>AddGlobalBuffer</c>); this says what goes in it.
    /// </summary>
    public Microsoft.Extensions.Logging.LogLevel? Buffer { get; set; }

    /// <summary>A level per provider alias (<c>Console</c>, <c>Debug</c>, <c>EventSource</c>, or whatever the host registered) for everything under this node — where it goes.</summary>
    public IDictionary<string, Microsoft.Extensions.Logging.LogLevel> Providers { get; } = new Dictionary<string, Microsoft.Extensions.Logging.LogLevel>(StringComparer.OrdinalIgnoreCase);
}

/// <summary>One rule of the data plane: a predicate over a sample, a level, a message.</summary>
public sealed class FathomLogRuleOptions
{
    /// <summary>The predicate, in the same grammar the data plane's <c>Where(string)</c> parses.</summary>
    public string When { get; set; } = string.Empty;

    /// <summary>At what level a match is logged.</summary>
    public Microsoft.Extensions.Logging.LogLevel Level { get; set; } = Microsoft.Extensions.Logging.LogLevel.Information;

    /// <summary>What to say; the sample's provenance, object and value ride along as properties.</summary>
    public string Message { get; set; } = string.Empty;
}
