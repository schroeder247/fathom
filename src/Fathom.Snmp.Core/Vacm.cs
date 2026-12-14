// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// A view (RFC 3415 vacmViewTreeFamily): an ordered set of subtree rules, each included or excluded. Rules are
/// held as unresolved <see cref="SnmpObjectReference"/>s and resolve when the owning <see cref="Vacm"/> freezes — so a
/// MIB provider resolver can be supplied at any point before serving, and configure-call order never matters. An OID
/// is <b>in view</b> per the longest resolved subtree that is a prefix of it — and where two rules name the
/// same subtree, the exclusion wins, so declaration order never decides access. If none matches, it is excluded.
/// <para>
/// A view may also carry <b>predicates</b> (<see cref="Include(Func{Oid, bool})"/>): membership tests the agent
/// runs per varbind rather than subtrees it matches against. A predicate says things a subtree cannot — "every
/// object the MIB declares writable", "column 3 of any table" — and it is evaluated late, so it also covers OIDs
/// no MIB provider enumerates. See <see cref="Matches"/> for how the two shapes combine.
/// </para>
/// </summary>
public sealed class VacmView : IReadOnlyList<(SnmpObjectReference Subtree, bool Included)>
{
    private readonly List<(SnmpObjectReference Subtree, bool Included)> _rules = new();
    private readonly List<Func<Oid, bool>> _matches = new();
    private bool _frozen;

    /// <summary>Include a subtree in the view.</summary>
    public VacmView Include(SnmpObjectReference subtree) { VerifyMutable(); _rules.Add((subtree, true)); return this; }
    /// <summary>Exclude a subtree from the view.</summary>
    public VacmView Exclude(SnmpObjectReference subtree) { VerifyMutable(); _rules.Add((subtree, false)); return this; }

    // The owning Vacm resolves each view exactly once, at freeze. After that the resolved snapshot is what
    // serves, so a late rule would change nothing — and a silently ignored Exclude is an access-control rule
    // the operator believes is in force. Refuse it here as Vacm refuses its own late configuration.
    private void VerifyMutable()
    {
        if (_frozen)
            throw new InvalidOperationException("this Vacm is serving and can no longer be configured (it froze on first use).");
    }

    /// <summary>
    /// Include every OID a predicate accepts. Call again to add another — predicates admit independently, so
    /// several read as "or". To carve out, compose the negation into the lambda (<c>oid =&gt; mine(oid) &amp;&amp;
    /// !oid.StartsWith(secret)</c>) or add an <see cref="Exclude(SnmpObjectReference)"/> subtree, which wins outright.
    /// </summary>
    /// <param name="match">The membership test, run against each requested OID.</param>
    public VacmView Include(Func<Oid, bool> match)
    {
        ArgumentNullException.ThrowIfNull(match);
        VerifyMutable();
        _matches.Add(match);
        return this;
    }

    // ---- IReadOnlyList: a view IS its ordered rules (inspectable, LINQ-able) ----
    /// <summary>The rule at <paramref name="index"/>.</summary>
    public (SnmpObjectReference Subtree, bool Included) this[int index] => _rules[index];
    /// <summary>The number of rules.</summary>
    public int Count => _rules.Count;
    /// <summary>Enumerate the rules in declaration order.</summary>
    public IEnumerator<(SnmpObjectReference Subtree, bool Included)> GetEnumerator() => _rules.GetEnumerator();
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>
    /// The predicates declared on this view, in declaration order — a lambda rule stays as inspectable as a
    /// subtree one. They combine with the subtree rules exactly as an operator would expect: the longest
    /// matching subtree still decides where it matches, so <b>an explicit exclusion is absolute</b>; a predicate
    /// only gets a say over OIDs no subtree rule covers. With no predicates the behaviour is the plain RFC 3415
    /// rule, unchanged.
    /// </summary>
    public IReadOnlyList<Func<Oid, bool>> Matches => _matches;

    internal ResolvedView Resolve(Func<string, Oid> resolver)
    {
        ResolvedView resolved = new(_rules.Select(r => (r.Subtree.Resolve(resolver).Oid, r.Included)).ToArray(), _matches.ToArray());
        _frozen = true;   // resolved means serving: further rules could not take effect, so they are refused
        return resolved;
    }
}

/// <summary>A frozen, resolved view — the immutable form the agent consults per varbind.</summary>
internal sealed class ResolvedView
{
    private readonly (Oid Subtree, bool Included)[] _entries;
    private readonly Func<Oid, bool>[] _matches;

    internal ResolvedView((Oid, bool)[] entries, Func<Oid, bool>[] matches)
    {
        _entries = entries;
        _matches = matches;
    }

    /// <summary>Whether <paramref name="oid"/> is in this view (longest matching subtree wins; see <see cref="VacmView.Matches"/>).</summary>
    public bool Contains(Oid oid)
    {
        bool included = false;
        int best = -1;
        foreach ((Oid subtree, bool isIncluded) in _entries)
        {
            if (!oid.StartsWith(subtree)) continue;
            if (subtree.Length > best) { best = subtree.Length; included = isIncluded; }
            // Two rules over the SAME subtree are a contradiction, and an access-control contradiction must
            // resolve to deny — otherwise Include("x").Exclude("x") and Exclude("x").Include("x") mean
            // different things, and one of the two orders quietly grants what the operator wrote to forbid.
            else if (subtree.Length == best && !isIncluded) included = false;
        }

        if (best >= 0) return included;   // a subtree rule spoke — including an exclusion, which is absolute
        foreach (Func<Oid, bool> match in _matches)
            if (match(oid)) return true;
        return false;
    }
}

/// <summary>What a VACM view says about one object — the three answers RFC 3415 distinguishes.</summary>
public enum VacmAccess
{
    /// <summary>No view of this kind was granted: the empty view (RFC 3415 §3.2(4)).</summary>
    NoView,

    /// <summary>A view exists and does not contain the object.</summary>
    Excluded,

    /// <summary>The view contains the object.</summary>
    Granted,
}

/// <summary>
/// View-based Access Control (RFC 3415), configured fluently. Map a security name (a v1/v2c community) to a
/// group, define named views as OID-subtree rules, and grant each group its read, write and notify views
/// (RFC 3415 §2.5: "a group's access rights are given by a read-view, a write-view and a notify-view"):
/// <code>
/// new Vacm()
///     .AddCommunity("public", "readers").AddCommunity("private", "admins")
///     .AddView("systemOnly", include: "1.3.6.1.2.1.1").AddView("all", include: "1.3.6.1")
///     .Grant("readers", readView: "systemOnly").Grant("admins", readView: "all", writeView: "all");
/// </code>
/// Apply it with <see cref="VacmAgent"/> to confine what a caller can read or write.
/// <para>
/// A Vacm <b>is</b> its declared views — it implements <see cref="IReadOnlyDictionary{TKey,TValue}"/> over
/// them, so <c>vacm["ops"]</c>, <c>vacm.Keys</c>, <c>foreach (var view in vacm)</c> and any LINQ query answer
/// "which views did I declare, and what is in them?" without reflection. The dictionary face delegates; it
/// never inherits <c>Dictionary</c>. Groups and grants are asked for by their own verbs
/// (<see cref="GroupFor"/>, <see cref="AccessFor"/>), because a Vacm has one collection of things and three
/// kinds of rule about them.
/// </para>
/// </summary>
public sealed class Vacm : IReadOnlyDictionary<string, VacmView>
{
    private readonly Dictionary<(int Model, string Name), string> _groups = new();
    private readonly Dictionary<string, VacmView> _views = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string? Read, string? Write, string? Notify)> _access = new(StringComparer.Ordinal);
    private Func<string, Oid> _resolveSubtree = Oid.Parse;
    private readonly Lazy<Frozen> _frozen;

    /// <summary>Create an empty access-control configuration (configure fluently; it freezes on first use).</summary>
    public Vacm() => _frozen = new Lazy<Frozen>(BuildFrozen);

    private sealed record Frozen(
        IReadOnlyDictionary<(int Model, string Name), string> Groups,
        IReadOnlyDictionary<string, ResolvedView> Views,
        IReadOnlyDictionary<string, (string? Read, string? Write, string? Notify)> Access);

    /// <summary>
    /// Resolve view <see cref="SnmpObjectReference"/> names to subtree OIDs with <paramref name="resolver"/> (a MIB
    /// name → node OID). The default parses dotted OIDs; the MIB layer's <c>WithMib(mib)</c> supplies a
    /// MIB-aware resolver so views can be built from object names and MIB selections. View rules stay
    /// unresolved until the Vacm freezes on first use, so this may be called <b>at any point</b> before serving —
    /// configure-call order never changes meaning.
    /// </summary>
    public Vacm ResolveSubtreesWith(Func<string, Oid> resolver)
    {
        VerifyMutable();
        _resolveSubtree = resolver ?? throw new ArgumentNullException(nameof(resolver));
        return this;
    }

    /// <summary>
    /// Map a v1/v2c community (the security name, RFC 3584 §2.1) to a group — for <b>both</b> versions by
    /// default, because a community string is a community string and the grant is identical either way.
    /// Pass <paramref name="securityModel"/> (1 = v1, 2 = v2c) to admit only one of them.
    /// </summary>
    /// <remarks>
    /// This used to default to v2c alone, which meant a VACM-protected agent silently DROPPED every SNMPv1
    /// request: no group for (1, community) reads as an unmapped principal, and an unmapped principal is
    /// dropped without a response — indistinguishable, from the manager's side, from a wrong community. A
    /// field full of v1-only gear (older UPSes, printers, industrial controllers) would have gone quiet with
    /// no diagnosis available. net-snmp's <c>com2sec</c> maps the community once and both
    /// <c>group … v1 …</c> and <c>group … v2c …</c> use it; this now matches that expectation.
    /// <para>
    /// Admitting v1 grants nothing new: it is the same community, mapped to the same group, confined by the
    /// same view. Only the wire version differs. Narrow it explicitly where a deployment has decided v1 is
    /// not acceptable.
    /// </para>
    /// </remarks>
    /// <param name="community">The community string, which RFC 3584 makes the security name.</param>
    /// <param name="group">The VACM group it belongs to.</param>
    /// <param name="securityModel">1 = v1, 2 = v2c; omit for both.</param>
    public Vacm AddCommunity(string community, string group, int? securityModel = null)
    {
        VerifyMutable();
        if (securityModel is { } model)
        {
            _groups[(model, community)] = group;
            return this;
        }
        _groups[(1, community)] = group;
        _groups[(2, community)] = group;
        return this;
    }

    /// <summary>Map an SNMPv3 USM user (security model 3) to a group — the v3 principal reaches VACM via the request context.</summary>
    public Vacm AddUser(string userName, string group)
    {
        VerifyMutable();
        _groups[(3, userName)] = group;
        return this;
    }

    /// <summary>
    /// Add included subtrees to a named view — the unified <see cref="SnmpObjectReference"/> verb: dotted OIDs, MIB object
    /// names, MIB objects, and MIB selections (<c>ToRefs()</c>). Call again to add more; use
    /// <see cref="Exclude"/> to carve out.
    /// </summary>
    public Vacm AddView(string name, params SnmpObjectReference[] include)
    {
        ArgumentNullException.ThrowIfNull(include);
        VerifyMutable();
        VacmView view = ViewOf(name);
        foreach (SnmpObjectReference subtree in include) view.Include(subtree);
        return this;
    }

    /// <summary>
    /// Configure a named view with a nested builder — the named-policy shape (<c>options.AddPolicy(name,
    /// p =&gt; …)</c>): <c>vacm.AddView("ops", v =&gt; v.Include("system").Exclude("1.3.6.1.2.1.2"))</c>.
    /// </summary>
    public Vacm AddView(string name, Action<VacmView> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        VerifyMutable();
        configure(ViewOf(name));
        return this;
    }

    /// <summary>
    /// Add a <b>predicate</b> to a named view — membership as a lambda instead of a subtree:
    /// <code>
    /// vacm.AddView("ops", oid =&gt; oid.StartsWith(system))
    ///     .AddView("noVendor", oid =&gt; !oid.StartsWith(enterprises));
    /// </code>
    /// Prefer this over enumerating a MIB provider with <c>ToRefs()</c> when the selection is a property rather than
    /// a set: the predicate is evaluated per request, so it also covers OIDs the MIB provider never listed, and it
    /// stays one rule where a large selection would become thousands. The MIB layer's
    /// <c>AddView(name, mib, node =&gt; …)</c> overload writes the same predicate over MIB metadata.
    /// <para>
    /// There is deliberately no dynamic-LINQ string form here: <c>string</c> already means "a subtree, by OID or
    /// object name" in every view verb, and a second meaning for the same argument type would be a trap.
    /// </para>
    /// </summary>
    /// <param name="name">The view's name.</param>
    /// <param name="match">The membership test, run against each requested OID.</param>
    public Vacm AddView(string name, Func<Oid, bool> match)
    {
        ArgumentNullException.ThrowIfNull(match);
        VerifyMutable();
        ViewOf(name).Include(match);
        return this;
    }

    /// <summary>Add excluded subtrees to a named view (same <see cref="SnmpObjectReference"/> shapes as <see cref="AddView(string, SnmpObjectReference[])"/>).</summary>
    public Vacm Exclude(string name, params SnmpObjectReference[] subtrees)
    {
        ArgumentNullException.ThrowIfNull(subtrees);
        VerifyMutable();
        VacmView view = ViewOf(name);
        foreach (SnmpObjectReference subtree in subtrees) view.Exclude(subtree);
        return this;
    }

    /// <summary>
    /// Grant a group its read, write and/or notify views by name — RFC 3415's <c>vacmAccessReadViewName</c>,
    /// <c>vacmAccessWriteViewName</c> and <c>vacmAccessNotifyViewName</c> (§2.5); an unset view denies that
    /// access. The read and write views are enforced by <see cref="VacmAgent"/>. The notify view is the one a
    /// notification originator applies to each varbind of a trap or inform it sends (RFC 3413 §3.3.1, via
    /// <c>isAccessAllowed</c> with viewType <c>notify</c>): Fathom's sender does not consult a <see cref="Vacm"/>
    /// today, so the notify view is declared and inspectable (<see cref="AccessFor"/>, <see cref="InView"/>) but
    /// not yet enforced on the sending path — the place it will be is a sender decorator, the mirror of
    /// <see cref="VacmAgent"/>.
    /// </summary>
    /// <param name="group">The group (RFC 3415 §2.1) the grant applies to.</param>
    /// <param name="readView">The view a GET/GETNEXT/GETBULK may reach, or null to deny reads.</param>
    /// <param name="writeView">The view a SET may reach, or null to deny writes.</param>
    /// <param name="notifyView">The view a notification's varbinds must lie in, or null to deny notifications.</param>
    public Vacm Grant(string group, string? readView = null, string? writeView = null, string? notifyView = null)
    {
        VerifyMutable();
        _access[group] = (readView, writeView, notifyView);
        return this;
    }

    /// <summary>The group for a (securityModel, securityName), or null if none.</summary>
    public string? GroupFor(int securityModel, string securityName)
        => Freeze().Groups.TryGetValue((securityModel, securityName), out string? g) ? g : null;

    /// <summary>The read, write and notify view names granted to a group (RFC 3415 §2.5) — each null where that access is denied.</summary>
    public (string? Read, string? Write, string? Notify) AccessFor(string group)
        => Freeze().Access.TryGetValue(group, out (string?, string?, string?) a) ? a : (null, null, null);

    /// <summary>Whether an OID is in the named view (a null/unknown view contains nothing).</summary>
    public bool InView(string? viewName, Oid oid) => Admits(viewName, oid) is VacmAccess.Granted;

    /// <summary>
    /// <b>Which answer the view gives</b> — the three RFC 3415 distinguishes, kept distinct at the type.
    /// </summary>
    /// <remarks>
    /// "You hold no view of this kind" and "your view excludes this object" are different facts and RFC 3413
    /// §3.2(5) gives them different answers on the wire — `authorizationError(16)` with index 0, against
    /// `noAccess(6)` with the binding's index. <see cref="InView"/> returned <see langword="false"/> for both,
    /// so a caller had already lost the distinction before it chose a status, and every denial read as the
    /// same one (A11).
    /// </remarks>
    /// <param name="viewName">The view the group was granted, or <see langword="null"/> when it was granted none.</param>
    /// <param name="oid">The object being reached for.</param>
    public VacmAccess Admits(string? viewName, Oid oid)
        => viewName is null || !Freeze().Views.TryGetValue(viewName, out ResolvedView? view)
            ? VacmAccess.NoView                      // RFC 3415 §3.2(4): the empty view
            : view.Contains(oid) ? VacmAccess.Granted : VacmAccess.Excluded;

    // ---- IReadOnlyDictionary<string, VacmView>: a Vacm IS its declared views ----

    /// <summary>The declared view named <paramref name="name"/> — inspect its rules (<c>vacm["ops"]</c> is an <see cref="IReadOnlyList{T}"/> of them).</summary>
    /// <exception cref="KeyNotFoundException">No view of that name is declared; ask with <see cref="TryGetValue"/> instead.</exception>
    public VacmView this[string name]
        => _views.TryGetValue(name, out VacmView? view) ? view : throw new KeyNotFoundException($"no view named '{name}' is defined");

    /// <summary>The declared view names.</summary>
    public IEnumerable<string> Keys => _views.Keys;

    /// <summary>The declared views.</summary>
    public IEnumerable<VacmView> Values => _views.Values;

    /// <summary>How many views are declared.</summary>
    public int Count => _views.Count;

    /// <summary>Whether a view of that name is declared.</summary>
    /// <param name="key">The view name.</param>
    public bool ContainsKey(string key) => _views.ContainsKey(key);

    /// <summary>Try to read the declared view named <paramref name="key"/>.</summary>
    /// <param name="key">The view name.</param>
    /// <param name="value">The view, when one is declared.</param>
    public bool TryGetValue(string key, [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out VacmView value) => _views.TryGetValue(key, out value);

    /// <summary>Enumerate the declared views, by name.</summary>
    public IEnumerator<KeyValuePair<string, VacmView>> GetEnumerator() => _views.GetEnumerator();

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

    private VacmView ViewOf(string name) => _views.TryGetValue(name, out VacmView? v) ? v : _views[name] = new VacmView();

    private void VerifyMutable()
    {
        if (_frozen.IsValueCreated)
            throw new InvalidOperationException("this Vacm is serving and can no longer be configured (it froze on first use).");
    }

    /// <summary>Whether the configuration has frozen (first use, or an explicit <see cref="MakeReadOnly"/>).</summary>
    public bool IsReadOnly => _frozen.IsValueCreated;

    /// <summary>
    /// Freeze eagerly — resolving every view rule NOW, so a bad rule throws where the configuration was
    /// written instead of inside the first served request (the <c>JsonSerializerOptions.MakeReadOnly</c> /
    /// <c>ValidateOnStart</c> pairing; without it a Lazy-cached failure would poison every request).
    /// </summary>
    public void MakeReadOnly() => Freeze();

    // Freeze-on-first-use (our Asn1SerializerOptions/MibProvider idiom) via Lazy<T> — the built-in for
    // exactly-once deferred construction: the first served request resolves every view rule with the final
    // resolver and publishes ONE immutable snapshot; mutation while serving is a configuration error.
    private Frozen Freeze() => _frozen.Value;

    private Frozen BuildFrozen()
    {
        var views = _views.ToDictionary(kv => kv.Key, kv => kv.Value.Resolve(_resolveSubtree), StringComparer.Ordinal);
        return new Frozen(
            new Dictionary<(int, string), string>(_groups),
            views,
            new Dictionary<string, (string?, string?, string?)>(_access, StringComparer.Ordinal));
    }
}

/// <summary>
/// An <see cref="ISnmpAgent"/> decorator that enforces <see cref="Vacm"/> access control (RFC 3415). A read of
/// an out-of-view object returns <c>noSuchObject</c> (GET) / <c>endOfMibView</c> (GETNEXT/BULK) rather than the
/// value, and a write of one is refused with <c>noAccess</c>; a group granted no view of the kind the
/// operation needs — no read view for a read, no write view for a write — is refused whole with
/// <c>authorizationError</c> (RFC 3413 §3.2(5)). An unknown community (no
/// group) is dropped. Compose it over any agent: <c>new VacmAgent(new SnmpAgent(data), vacm)</c>. Access is keyed
/// on the request context's (securityModel, securityName) — communities for v1/v2c, the USM user name for v3
/// (map it with <see cref="Vacm.AddUser"/>).
/// </summary>
public sealed class VacmAgent : ISnmpAgent
{
    private readonly ISnmpAgent _inner;
    private readonly Vacm _vacm;

    /// <summary>Wrap <paramref name="inner"/>, enforcing <paramref name="vacm"/>.</summary>
    public VacmAgent(ISnmpAgent inner, Vacm vacm)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _vacm = vacm ?? throw new ArgumentNullException(nameof(vacm));
    }

    /// <inheritdoc/>
    public async ValueTask<SnmpMessage?> HandleAsync(SnmpMessage request, SnmpRequestContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        // Key access on the real (securityModel, securityName) pair — for v3 that is (3, the USM user name).
        string? group = _vacm.GroupFor(context.SecurityModel, context.SecurityName);
        if (group is null) return null; // no group for this security name → drop, like a wrong community

        // The principal is now vetted: this Vacm's com2sec mapping accepted it. Say so downstream, or a
        // responder's own single-community gate would discard every community but one and make the
        // many-communities-to-groups mapping (the point of RFC 3415) unreachable. Only mapped principals
        // get here — an unmapped one was dropped above — so this grants nothing the operator did not declare.
        context = context with { PrincipalVetted = true };

        (string? read, string? write, _) = _vacm.AccessFor(group);   // the notify view governs the sending path, not this one
        Pdu pdu = request.Pdu;

        bool isV1 = request.Version == SnmpVersion.V1;   // RFC 1157: no exception values, statuses stop at 5

        if (pdu.Type == PduType.SetRequest)
        {
            // Two different denials, answered differently -- which is the whole point of asking Admits rather
            // than InView. RFC 3413 §3.2(5): a principal granted NO write view at all is a configuration-level
            // refusal, authorizationError(16) with index 0, because no single binding is at fault. RFC 3416
            // §4.2.5.1: a binding outside a view that *exists* is noAccess(6) with that binding's index.
            // Answering both as noAccess told a manager to go looking for the wrong problem (A11).
            for (int i = 0; i < pdu.Varbinds.Count; i++)
                switch (_vacm.Admits(write, pdu.Varbinds[i].Oid))
                {
                    case VacmAccess.NoView:
                        return Denied(request, errorStatus: SnmpErrorStatus.AuthorizationError, errorIndex: 0);
                    case VacmAccess.Excluded:
                        return Denied(request, errorStatus: SnmpErrorStatus.NoAccess, errorIndex: i + 1);
                    default:
                        break;
                }
            // Every binding is inside the granted write view: hand the grant down, so the responder applies a
            // write this layer authorised rather than refusing it for want of a write community of its own.
            return await _inner.HandleAsync(request, context with { WriteView = oid => _vacm.InView(write, oid) }, cancellationToken).ConfigureAwait(false);
        }

        // The same two denials on a read. A group granted no read view at all -- RFC 3415 §3.2's noSuchView, or
        // noAccessEntry for one granted nothing -- is authorizationError(16), index 0 (RFC 3413 §3.2(5)), as it
        // is on a write. Left to the traversal below, a view that holds nothing answers noSuchObject and
        // endOfMibView, which tell a manager the agent has no such objects when what it has is no right to them.
        // Only a request earns the refusal: anything else goes on to the responder, which drops it. And only
        // from a version that has the status: RFC 1157 has none, and its own answer to a name its view does
        // not hold -- noSuchName, naming the binding (§4.1.2, §4.1.3) -- is what a v1 manager is given below
        // for a view that holds nothing.
        if (!isV1 && pdu.Type is PduType.GetRequest or PduType.GetNextRequest or PduType.GetBulkRequest
            && pdu.Varbinds.Count > 0 && _vacm.Admits(read, pdu.Varbinds[0].Oid) is VacmAccess.NoView)
            return Denied(request, errorStatus: SnmpErrorStatus.AuthorizationError, errorIndex: 0);

        // RFC 3415 places the view INSIDE the operation: narrow the context so the responder's traversal skips
        // denied subtrees (a GETNEXT/GETBULK walk continues past them instead of terminating).
        SnmpRequestContext confined = context with { ReadView = oid => _vacm.InView(read, oid) };
        SnmpMessage? response = await _inner.HandleAsync(request, confined, cancellationToken).ConfigureAwait(false);
        if (response is null) return null;

        if (pdu.Type != PduType.GetRequest) return response; // traversal already confined by the view

        // GET is exact-OID: an out-of-view object answers noSuchObject (RFC practice), masked here.
        //
        // Except under v1, where noSuchObject does not exist. It is a context-specific NULL tag from
        // RFC 3416 (0x80), and a v1 manager cannot decode it — SnmpAgent is careful never to emit one on a
        // v1 message, and this decorator sits above it and was not. RFC 1157 §4.1.2 signals the same thing
        // with error-status noSuchName(2) and the binding's 1-based index, which is also what RFC 3584 §4.3
        // maps noAccess to. So a denied v1 GET becomes an error response naming the first denied binding.
        if (isV1)
        {
            for (int i = 0; i < response.Pdu.Varbinds.Count; i++)
                if (!_vacm.InView(read, response.Pdu.Varbinds[i].Oid))
                    return Denied(request, errorStatus: SnmpErrorStatus.NoAccess, errorIndex: i + 1);
            return response;
        }

        var masked = new Varbind[response.Pdu.Varbinds.Count];
        for (int i = 0; i < masked.Length; i++)
        {
            Varbind vb = response.Pdu.Varbinds[i];
            masked[i] = _vacm.InView(read, vb.Oid) ? vb : new Varbind(vb.Oid, SnmpValue.Exception(SmiType.NoSuchObject));
        }
        return response with { Pdu = response.Pdu with { Varbinds = masked } };
    }

    // The status is RFC 3416's; the codec translates it for a v1 peer (SnmpErrorStatus.ForVersion), so this
    // decorator says what it means and nothing here has to know which version asked.
    private static SnmpMessage Denied(SnmpMessage request, SnmpErrorStatus errorStatus, int errorIndex) => request with
    {
        Pdu = new Pdu
        {
            Type = PduType.Response,
            RequestId = request.Pdu.RequestId,
            Status = errorStatus,
            ErrorIndex = errorIndex,
            Varbinds = request.Pdu.Varbinds,
        },
    };
}

/// <summary>The fluent verb for <see cref="VacmAgent"/> — every other agent decorator chains, so this one does too.</summary>
public static class VacmAgentExtensions
{
    /// <summary>
    /// Enforce <paramref name="vacm"/> on this agent — <c>new SnmpAgent(data).WithVacm(vacm).Serve()</c>.
    /// The configuration freezes HERE (every view rule resolves), so a typo fails where the line was
    /// written, not inside the first served request.
    /// </summary>
    /// <param name="agent">The agent to gate.</param>
    /// <param name="vacm">The access configuration.</param>
    public static ISnmpAgent WithVacm(this ISnmpAgent agent, Vacm vacm)
    {
        ArgumentNullException.ThrowIfNull(vacm);
        vacm.MakeReadOnly();
        return new VacmAgent(agent, vacm);
    }
}
