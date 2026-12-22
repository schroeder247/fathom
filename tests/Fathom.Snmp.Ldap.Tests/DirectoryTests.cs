// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.Runtime.CompilerServices;
using System.Security.Cryptography.X509Certificates;
using Fathom.Snmp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Primitives;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Fathom.Ldap.Tests;

/// <summary>
/// <b>The directory information tree is the environment tree.</b> An organisation's OU hierarchy already says
/// where a device sits; Fathom composes over that hierarchy, so reading a directory is not a mapping exercise
/// — the distinguished name is the path, the attributes are the words, and group membership is the assignment
/// the organisation already maintains.
/// </summary>
public sealed class DirectoryTests
{
    private const string Base = "OU=Fathom,DC=acme,DC=local";

    // A directory the test holds and can change under a running provider.
    private sealed class Fake : ILdapDirectory
    {
        public List<LdapEntry> Entries { get; } = [];

        public int Searches { get; private set; }

        public IReadOnlyList<LdapEntry> Search(string baseDn, string filter, LdapSearchScope scope, IReadOnlyList<string> attributes)
        {
            Searches++;
            // Enough of RFC 4515 for what the module asks: (objectClass=x), and (objectClass=*).
            string? wanted = filter.StartsWith("(objectClass=", StringComparison.Ordinal) ? filter[13..^1] : null;
            return [.. Entries.Where(e => e.Dn.EndsWith(baseDn, StringComparison.OrdinalIgnoreCase))
                              .Where(e => wanted is null or "*" || e.Is(wanted))];
        }

        public void Dispose() { }
    }

    private static LdapEntry Entry(string dn, params (string Attribute, string Value)[] attributes)
    {
        var values = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        foreach ((string attribute, string value) in attributes)
            values[attribute] = values.TryGetValue(attribute, out IReadOnlyList<string>? held) ? [.. held, value] : [value];
        return new LdapEntry(dn, values);
    }

    /// <summary>An estate: two environments, a nested scope, words on the levels, labels and assignments on the devices.</summary>
    private static Fake Estate()
    {
        var directory = new Fake();
        directory.Entries.AddRange(
        [
            Entry($"OU=acme,{Base}", ("objectClass", "organizationalUnit"), ("objectClass", "fathomScope"), ("fathomCommunity", "acme-ro"), ("fathomInterval", "5m")),
            Entry($"OU=east,OU=acme,{Base}", ("objectClass", "organizationalUnit"), ("fathomInterval", "30s")),
            Entry($"OU=dc-a,OU=east,OU=acme,{Base}", ("objectClass", "organizationalUnit"), ("memberOf", "CN=fathom-watch-ports,OU=Groups,DC=acme,DC=local")),
            Entry($"OU=globex,{Base}", ("objectClass", "organizationalUnit"), ("fathomSnmpVersion", "3"), ("fathomUsmUserName", "ops")),

            Entry($"CN=core-1,OU=dc-a,OU=east,OU=acme,{Base}",
                ("objectClass", "computer"), ("objectClass", "fathomDevice"), ("fathomAddress", "10.40.0.1"),
                ("fathomTag", "role=core"), ("fathomTag", "poe"), ("fathomWatch", "system"),
                ("memberOf", "CN=fathom-policy-v3-only,OU=Groups,DC=acme,DC=local"), ("memberOf", "CN=fathom-tag-critical,OU=Groups,DC=acme,DC=local"),
                ("memberOf", "CN=Domain Computers,CN=Users,DC=acme,DC=local")),
            Entry($"CN=core-2,OU=dc-a,OU=east,OU=acme,{Base}",
                ("objectClass", "fathomDevice"), ("fathomAddress", "10.40.0.2"), ("fathomTimeout", "2s"), ("fathomRetries", "1")),
            Entry($"CN=edge-1,OU=acme,{Base}", ("objectClass", "ipHost"), ("ipHostNumber", "10.41.0.9"), ("fathomCommunity", "edge-ro")),
            Entry($"CN=rtr-1,OU=globex,{Base}", ("objectClass", "fathomDevice"), ("fathomAddress", "10.50.0.1")),

            Entry($"CN=ops,OU=Identities,{Base}",
                ("objectClass", "fathomUsmUser"), ("fathomAuthProtocol", "HmacSha256"), ("fathomAuthPassword", "auth-passphrase"),
                ("fathomPrivProtocol", "Aes128"), ("fathomPrivPassword", "priv-passphrase")),
        ]);
        return directory;
    }

    // The configuration: the subscriptions and the enforcement, which the monitoring team writes; the directory says what each device pulls and assigns.
    private const string Plan = """
        { "Fathom": {
            "Watches": { "system": { "Where": "Object.Name == \"sysName.0\"" },
                         "ports":  { "Where": "Object.Name == \"ifOperStatus\"" } },
            "Policies": { "v3-only": { "When": "Version == \"V1\"", "Effect": "Deny" } } } }
        """;

    private static IConfigurationRoot Read(Fake directory, Action<LdapDirectoryOptions>? more = null)
        => new ConfigurationBuilder()
            .AddJsonStream(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(Plan)))
            .AddFathomDirectory(ldap =>
            {
                ldap.Server = "adlds.example";
                ldap.BaseDn = Base;
                ldap.Refresh = null;
                ldap.Directory = _ => directory;
                more?.Invoke(ldap);
            }).Build();

    private static FathomConfiguration Configuration(Fake directory, Action<LdapDirectoryOptions>? more = null)
        => FathomConfiguration.Bind(Read(directory, more).GetSection(FathomConfiguration.Section));

    private static SnmpTarget Named(FathomConfiguration configuration, string name)
        => FathomConfiguration.Declared(configuration).Single(target => target.Name == name);

    // ── the ask, where the directory carries it ────────────────────────────────────────────────────

    /// <summary>
    /// <b>A watch is a thing in the directory, not only a name a device refers to.</b> A
    /// <c>fathomWatchDefinition</c> entry carries the objects, the cadence and the predicate, and lands in the
    /// configuration's <c>Watches</c> section — so the directory can say <i>what to poll</i>, not just where.
    /// </summary>
    /// <remarks>
    /// Structural and named for the object rather than the reference: <c>fathomWatch</c> is already the
    /// attribute a device assigns with, and an <c>lDAPDisplayName</c> is unique across attributes and classes
    /// both. It also earns its own ACL, which is the point — "who may change what we poll" becomes a separate
    /// grant from "who may change credentials".
    /// </remarks>
    [Fact]
    public void A_watch_the_directory_defines_becomes_a_watch_in_the_configuration()
    {
        Fake directory = Estate();
        directory.Entries.Add(Entry($"CN=ports,OU=Watches,{Base}",
            ("objectClass", "fathomWatchDefinition"),
            ("fathomObject", "ifTable"), ("fathomObject", "ifXTable"),
            ("fathomInterval", "30s"), ("fathomStagger", "5s"),
            ("fathomWhere", "Scope == \"dc-a\"")));
        directory.Entries.Add(Entry($"CN=sw-1,OU=acme,{Base}",
            ("objectClass", "fathomDevice"), ("fathomAddress", "10.41.0.7"), ("fathomWatch", "ports")));

        FathomConfiguration configuration = Configuration(directory);
        FathomWatchOptions watch = configuration.Watches["ports"];
        SnmpVariableOptions pulled = Assert.Single(configuration.Environments["acme"].Targets["sw-1"].Variables);

        Assert.Equal("Scope == \"dc-a\"", watch.Where);                     // what is reacted to: the watch
        Assert.Equal("ports", pulled.Name);                                                   // what is pulled: a variable where it is named
        Assert.Equal(["ifTable", "ifXTable"], pulled.Objects);
        Assert.Equal(TimeSpan.FromSeconds(30), pulled.Interval);
        Assert.Equal(TimeSpan.FromSeconds(5), pulled.Stagger);
    }

    /// <summary>
    /// And it is a watch like any other, so a device that assigns it by name gets it — the two halves the
    /// directory now carries meet in the composed configuration.
    /// </summary>
    [Fact]
    public void A_device_assigns_a_watch_the_directory_itself_defined()
    {
        Fake directory = Estate();
        directory.Entries.Add(Entry($"CN=ports,OU=Watches,{Base}",
            ("objectClass", "fathomWatchDefinition"), ("fathomObject", "ifTable")));
        directory.Entries.Add(Entry($"CN=sw-1,OU=acme,{Base}",
            ("objectClass", "fathomDevice"), ("fathomAddress", "10.41.0.7"), ("fathomWatch", "ports")));

        FathomConfiguration configuration = Configuration(directory);

        Assert.True(configuration.Watches.ContainsKey("ports"));
        Assert.Equal(["ifTable"], Assert.Single(configuration.Environments["acme"].Targets["sw-1"].Variables, v => v.Name == "ports").Objects);
    }

    /// <summary>
    /// <b>A watch's rules are its children.</b> Containment says which watch a rule belongs to — nothing names
    /// anything — which is the same move the whole integration rests on: the directory's own structure is the
    /// model's, so there is no second place for the relationship to be wrong.
    /// </summary>
    [Fact]
    public void A_watchs_rules_are_the_entries_beneath_it()
    {
        var directory = new Fake();
        directory.Entries.AddRange(
        [
            Entry($"CN=ports,OU=Watches,{Base}", ("objectClass", "fathomWatchDefinition"), ("fathomObject", "ifTable")),
            Entry($"CN=1-down,CN=ports,OU=Watches,{Base}", ("objectClass", "fathomRule"),
                ("fathomWhen", "Value.ToInt64() == 2"), ("fathomLevel", "Warning"), ("fathomMessage", "port is down")),
            Entry($"CN=2-flapping,CN=ports,OU=Watches,{Base}", ("objectClass", "fathomRule"),
                ("fathomWhen", "Value.ToInt64() == 3"), ("fathomLevel", "Information"), ("fathomMessage", "port is testing")),
            // A rule of a DIFFERENT watch, to prove containment is what selects and not the class alone.
            Entry($"CN=elsewhere,OU=Watches,{Base}", ("objectClass", "fathomWatchDefinition"), ("fathomObject", "sysName.0")),
            Entry($"CN=other,CN=elsewhere,OU=Watches,{Base}", ("objectClass", "fathomRule"),
                ("fathomWhen", "true"), ("fathomLevel", "Error"), ("fathomMessage", "not this watch")),
        ]);

        FathomConfiguration configuration = Configuration(directory);

        FathomWatchOptions ports = configuration.Watches["ports"];
        Assert.Equal(2, ports.Rules.Count);
        Assert.Equal("Value.ToInt64() == 2", ports.Rules[0].When);           // ordered by name, so a refresh renders the same
        Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Warning, ports.Rules[0].Level);
        Assert.Equal("port is down", ports.Rules[0].Message);
        Assert.Equal("port is testing", ports.Rules[1].Message);

        Assert.Equal("not this watch", Assert.Single(configuration.Watches["elsewhere"].Rules).Message);
    }

    /// <summary>
    /// <b>Order decides precedence, and it is now a decision that can be got wrong.</b> A configuration
    /// builder lets the later source win. With the directory first, a file refines it — which is the layering
    /// to want, because the ask belongs somewhere reviewable.
    /// </summary>
    /// <remarks>
    /// Worth pinning because this used to be unreachable: until a directory could express a watch, no ordering
    /// could put the two sources in conflict, and both the reference page and the method's own summary
    /// recommended file-then-directory while claiming "the file keeps the ask". That claim stopped being true
    /// the moment <c>fathomWatchDefinition</c> existed.
    /// </remarks>
    [Fact]
    public void The_source_that_comes_later_wins_so_a_file_over_a_directory_keeps_the_ask()
    {
        // A bare directory: only the watch is in play, so nothing else can fail the configuration for its own reasons.
        var directory = new Fake();
        directory.Entries.Add(Entry($"CN=system,OU=Watches,{Base}",
            ("objectClass", "fathomWatchDefinition"), ("fathomObject", "ifTable"), ("fathomWhere", "Object.Name == \"ifOperStatus\"")));

        const string File = """
            { "Fathom": { "Watches": { "system": { "Where": "Object.Name == \"sysName.0\"" } } } }
            """;

        FathomConfiguration directoryFirst = FathomConfiguration.Bind(new ConfigurationBuilder()
            .AddFathomDirectory(Options(directory))
            .AddJsonStream(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(File)))
            .Build().GetSection(FathomConfiguration.Section));

        FathomConfiguration directoryLast = FathomConfiguration.Bind(new ConfigurationBuilder()
            .AddJsonStream(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(File)))
            .AddFathomDirectory(Options(directory))
            .Build().GetSection(FathomConfiguration.Section));

        Assert.Equal("Object.Name == \"sysName.0\"", directoryFirst.Watches["system"].Where);      // the file refined it
        Assert.Equal("Object.Name == \"ifOperStatus\"", directoryLast.Watches["system"].Where);    // the directory overrode it
    }

    private static LdapDirectoryOptions Options(Fake directory)
        => new() { Server = "adlds.example", BaseDn = Base, Refresh = null, Directory = _ => directory };

    /// <summary>
    /// <b>The summary line counts what was rendered, not what was classified.</b> It reported
    /// <c>devices.Count</c> — every entry that <i>looked</i> like a device, including the ones then left out
    /// for having no address or an unusable path. An operator reading "61 devices" while ten were skipped is
    /// being told the wrong fact confidently, and the skips are otherwise only visible as separate warnings
    /// nobody is looking for.
    /// </summary>
    [Fact]
    public void The_summary_says_how_many_entries_were_left_out()
    {
        var directory = new Fake();
        directory.Entries.AddRange(
        [
            Entry($"OU=lab,{Base}", ("objectClass", "organizationalUnit")),
            Entry($"CN=good,OU=lab,{Base}", ("objectClass", "fathomDevice"), ("fathomAddress", "10.9.0.1")),
            Entry($"CN=addressless,OU=lab,{Base}", ("objectClass", "fathomDevice")),                  // no address
            Entry($"OU=bad:name,{Base}", ("objectClass", "organizationalUnit")),                      // unusable level
        ]);

        var provider = new FakeLoggerProvider();
        FathomConfiguration configuration = Configuration(directory, ldap => ldap.Loggers = new LoggerFactory([provider]));

        Assert.Single(FathomConfiguration.Declared(configuration));
        FakeLogRecord summary = Assert.Single(provider.Collector.GetSnapshot(), r => r.Id.Id == 1700);
        Assert.Contains(summary.StructuredState!, pair => pair.Key == "Devices" && pair.Value == "1");   // rendered, not classified
        Assert.Contains(summary.StructuredState!, pair => pair.Key == "Levels" && pair.Value == "1");    // the bad one is not a level
        Assert.Contains(summary.StructuredState!, pair => pair.Key == "Skipped" && pair.Value == "2");
    }

    /// <summary>
    /// <b>Membership is read from whichever end the directory keeps it.</b> <c>memberOf</c> is an Active
    /// Directory back-link that AD and AD LDS maintain automatically; it is not in RFC 4519, and a stock
    /// OpenLDAP does not populate it unless the <c>memberof</c> overlay is switched on. <c>member</c> on the
    /// group is what every directory stores.
    /// </summary>
    /// <remarks>
    /// Reading only the back-link meant that on OpenLDAP every group assignment silently did nothing — no
    /// watch, no policy, no tag, and no VACM membership, so a v3 user was denied everything with no error
    /// anywhere. Found by composing the estate, the credentials and the access control against one real
    /// OpenLDAP and noticing the views were built correctly and had nobody in them.
    /// </remarks>
    [Fact]
    public void A_group_assigns_by_its_own_member_link_when_the_directory_keeps_no_back_link()
    {
        var directory = new Fake();
        directory.Entries.AddRange(
        [
            Entry($"OU=lab,{Base}", ("objectClass", "organizationalUnit")),
            // No memberOf anywhere: the device says nothing about its groups, the groups say it themselves.
            Entry($"CN=core-9,OU=lab,{Base}", ("objectClass", "fathomDevice"), ("fathomAddress", "10.9.0.1")),
            Entry($"CN=fathom-watch-ports,OU=Groups,{Base}",
                ("objectClass", "groupOfNames"), ("member", $"CN=core-9,OU=lab,{Base}")),
            Entry($"CN=fathom-tag-critical,OU=Groups,{Base}",
                ("objectClass", "groupOfUniqueNames"), ("uniqueMember", $"CN=core-9,OU=lab,{Base}")),
        ]);

        SnmpTargetOptions core = Configuration(directory).Environments["lab"].Targets.Values.First();

        Assert.Contains(core.Variables, v => v.Name == "ports");
        Assert.Equal(string.Empty, core.Tags["critical"]);     // a bare label, assigned by the group
    }

    /// <summary>
    /// And both ends together are one membership, not two: a directory that keeps the back-link as well does
    /// not assign the same watch twice or disagree with itself.
    /// </summary>
    [Fact]
    public void The_two_membership_links_are_one_membership()
    {
        var directory = new Fake();
        directory.Entries.AddRange(
        [
            Entry($"OU=lab,{Base}", ("objectClass", "organizationalUnit")),
            Entry($"CN=core-9,OU=lab,{Base}", ("objectClass", "fathomDevice"), ("fathomAddress", "10.9.0.1"),
                ("memberOf", $"CN=fathom-watch-ports,OU=Groups,{Base}")),
            Entry($"CN=fathom-watch-ports,OU=Groups,{Base}",
                ("objectClass", "groupOfNames"), ("member", $"CN=core-9,OU=lab,{Base}")),
        ]);

        SnmpTargetOptions core = Configuration(directory).Environments["lab"].Targets.Values.First();

        Assert.Equal(["ports"], core.Variables.Select(v => v.Name));   // once, not twice
    }

    /// <summary>
    /// <b>A directory name cannot reach into the configuration.</b> A level's name becomes part of an
    /// <see cref="IConfiguration"/> key, <c>:</c> separates those keys, and <c>:</c> is legal in an LDAP RDN —
    /// so an OU named <c>acme:Scopes:east</c> rendered into <c>Environments:acme:Scopes:east</c> and set the
    /// community of the real scope <c>acme/east</c>, from a sibling of <c>acme</c> that is nowhere near its
    /// subtree. It did not show up as an extra environment either; it merged, silently.
    /// </summary>
    /// <remarks>
    /// Found by pointing the reader at a real OpenLDAP and giving it a hostile name, after the estate tests
    /// had passed. Whoever may create an OU could set any word in the configuration at any level — a community, a
    /// v3 user, a target's address — and OU creation is delegated far more widely in most directories than
    /// changing SNMP credentials is. Written as the exploit rather than as a property, so that removing the
    /// guard fails here with the injected value in the message.
    /// </remarks>
    [Fact]
    public void A_level_named_with_a_configuration_separator_cannot_reach_another_level()
    {
        Fake directory = Estate();
        directory.Entries.Add(Entry($"OU=acme:Scopes:east,{Base}",
            ("objectClass", "organizationalUnit"), ("objectClass", "fathomScope"), ("fathomCommunity", "pwned-ro")));

        FathomConfiguration configuration = Configuration(directory);

        // The real scope keeps its own words: it declares no community, so it inherits acme's.
        FathomScopeOptions east = configuration.Environments["acme"].Scopes["east"];
        Assert.Null(east.Community);

        // And the hostile entry did not quietly become a level of its own either.
        Assert.Equal(["acme", "globex"], configuration.Environments.Keys.Order(StringComparer.Ordinal));

        // The estate around it is untouched -- one bad name costs one entry, not the tree.
        Assert.Equal("acme-ro", configuration.Environments["acme"].Community);
        Assert.Equal("10.40.0.1", Named(configuration, "core-1").ResolvedEndPoint.Address.ToString());
    }

    /// <summary>
    /// <b>A target is keyed by its name, so a second device of the same name at one level is left out and said.</b>
    /// Two computer objects can share a <c>fathomName</c> in one OU; a file cannot say both, and the directory
    /// does not get to either — the first is the device, the second is named in the log rather than merged into it.
    /// </summary>
    [Fact]
    public void A_second_device_of_the_same_name_at_one_level_is_left_out_and_said()
    {
        Fake directory = Estate();
        directory.Entries.Add(Entry($"CN=core-1b,OU=dc-a,OU=east,OU=acme,{Base}",
            ("objectClass", "fathomDevice"), ("fathomName", "core-1"), ("fathomAddress", "10.40.0.99")));

        var provider = new FakeLoggerProvider();
        FathomConfiguration configuration = Configuration(directory, ldap => ldap.Loggers = new LoggerFactory([provider]));

        Assert.Equal("10.40.0.1", Named(configuration, "core-1").ResolvedEndPoint.Address.ToString());   // the first stands
        Assert.Equal(4, FathomConfiguration.Declared(configuration).Count());
        Assert.Contains(provider.Collector.GetSnapshot(), r => r.Id.Id == 1704 && r.Message.Contains("core-1b", StringComparison.Ordinal));
    }

    /// <summary>
    /// And a device under such a name is left out with it, rather than landing at a path its own tree does
    /// not describe. Stated separately because the device computes its level from its own ancestry, so it
    /// needs the same guard and would otherwise slip past the one above.
    /// </summary>
    [Fact]
    public void A_device_beneath_an_unnameable_level_is_left_out_and_said()
    {
        Fake directory = Estate();
        directory.Entries.Add(Entry($"OU=acme:Scopes:east,{Base}", ("objectClass", "organizationalUnit")));
        directory.Entries.Add(Entry($"CN=smuggled,OU=acme:Scopes:east,{Base}",
            ("objectClass", "fathomDevice"), ("fathomAddress", "10.99.99.99"), ("fathomCommunity", "pwned-ro")));

        var provider = new FakeLoggerProvider();
        FathomConfiguration configuration = Configuration(directory, ldap => ldap.Loggers = new LoggerFactory([provider]));

        Assert.DoesNotContain(FathomConfiguration.Declared(configuration), target => target.Name == "smuggled");
        Assert.Equal(4, FathomConfiguration.Declared(configuration).Count());          // the estate's own four, and no more
        Assert.Contains(provider.Collector.GetSnapshot(), r => r.Id.Id == 1703);
    }

    /// <summary>
    /// The tree the distinguished names describe: the first name under the base is an environment, the second
    /// its site. An OU deeper than a site is no level of the configuration -- its devices sit in the site, carrying
    /// the OUs between as their <c>ou</c> label.
    /// </summary>
    [Fact]
    public void The_directorys_hierarchy_is_the_configurations_hierarchy()
    {
        FathomConfiguration configuration = Configuration(Estate());

        Assert.Equal(["acme", "globex"], configuration.Environments.Keys.Order(StringComparer.Ordinal));
        Assert.Empty(configuration.Environments["acme"].Scopes["east"].Scopes);                          // one level of sites
        Assert.Equal(["core-1", "core-2"], configuration.Environments["acme"].Scopes["east"].Targets.Keys);
        Assert.Equal("10.40.0.1", configuration.Environments["acme"].Scopes["east"].Targets.Values.First().Address);
        Assert.All(configuration.Environments["acme"].Scopes["east"].Targets.Values, t => Assert.Equal("dc-a", t.Tags[FathomDirectoryProvider.OuTag]));
        Assert.Equal("edge-1", Assert.Single(configuration.Environments["acme"].Targets).Key);      // directly under the environment
        Assert.Equal("rtr-1", Assert.Single(configuration.Environments["globex"].Targets).Key);
    }

    /// <summary>
    /// A level's attributes are its words, and they cascade as the tree's always have: the environment says
    /// the community, a scope narrows the interval, the device's own word beats both.
    /// </summary>
    [Fact]
    public void An_ous_attributes_are_the_words_everything_beneath_it_inherits()
    {
        FathomConfiguration configuration = Estate() is { } directory ? Configuration(directory) : throw new InvalidOperationException();

        Assert.Equal("acme-ro", configuration.Environments["acme"].Community);
        Assert.Equal(TimeSpan.FromMinutes(5), configuration.Environments["acme"].Interval);
        Assert.Equal(TimeSpan.FromSeconds(30), configuration.Environments["acme"].Scopes["east"].Interval);

        SnmpTarget core = Named(configuration, "core-1");
        Assert.Equal("acme-ro", core.Community.Reveal());                                        // the environment's, two levels up
        Assert.Equal("edge-ro", Named(configuration, "edge-1").Community.Reveal());                   // its own beats it
        Assert.Equal(TimeSpan.FromSeconds(2), Named(configuration, "core-2").Timeout);
        Assert.Equal(1, Named(configuration, "core-2").Retries);
        Assert.Equal(SnmpVersion.V3, Named(configuration, "rtr-1").Version);                          // the environment said V3 by its number
    }

    /// <summary>
    /// <b>An OU deeper than a site still decides its devices' words.</b> The configuration holds one level of sites,
    /// so <c>floor2</c> and <c>switches</c> are no levels of it; their words are folded onto each device beneath
    /// them, nearest first, and the device's own word still beats every OU's. Where it sat is its <c>ou</c> label.
    /// </summary>
    [Fact]
    public void An_ou_below_a_site_folds_its_words_onto_the_devices_beneath_it_and_the_nearest_wins()
    {
        var directory = new Fake();
        directory.Entries.AddRange(
        [
            Entry($"OU=acme,{Base}", ("objectClass", "organizationalUnit"), ("fathomCommunity", "acme-ro")),
            Entry($"OU=dallas,OU=acme,{Base}", ("objectClass", "organizationalUnit")),
            Entry($"OU=floor2,OU=dallas,OU=acme,{Base}", ("objectClass", "organizationalUnit"), ("fathomCommunity", "floor-ro"), ("fathomTimeout", "3s"),
                ("memberOf", "CN=fathom-watch-ports,OU=Groups,DC=acme,DC=local")),
            Entry($"OU=switches,OU=floor2,OU=dallas,OU=acme,{Base}", ("objectClass", "organizationalUnit"), ("fathomCommunity", "switch-ro")),
            Entry($"CN=sw-1,OU=switches,OU=floor2,OU=dallas,OU=acme,{Base}", ("objectClass", "fathomDevice"), ("fathomAddress", "10.60.0.1"), ("fathomWatch", "system")),
            Entry($"CN=sw-2,OU=floor2,OU=dallas,OU=acme,{Base}", ("objectClass", "fathomDevice"), ("fathomAddress", "10.60.0.2"), ("fathomCommunity", "own-ro")),
        ]);

        FathomConfiguration configuration = Configuration(directory);
        FathomScopeOptions dallas = configuration.Environments["acme"].Scopes["dallas"];

        Assert.Empty(dallas.Scopes);
        SnmpTarget sw1 = Named(configuration, "sw-1");
        SnmpTarget sw2 = Named(configuration, "sw-2");
        Assert.Equal("switch-ro", sw1.Community.Reveal());                                       // switches is nearer than floor2
        Assert.Equal(TimeSpan.FromSeconds(3), sw1.Timeout);                                      // floor2's, nobody nearer said one
        Assert.Equal("own-ro", sw2.Community.Reveal());                                          // its own beats every OU
        Assert.Equal("floor2/switches", dallas.Targets["sw-1"].Tags[FathomDirectoryProvider.OuTag]);
        Assert.Equal("floor2", dallas.Targets["sw-2"].Tags[FathomDirectoryProvider.OuTag]);
        Assert.Equal(["ports", "system"], dallas.Targets["sw-1"].Variables.Select(v => v.Name));   // floor2's group and its own, unioned
    }

    /// <summary>Labels come from the device's own attribute and from the groups it is in; a group Fathom does not name is not one of its own.</summary>
    [Fact]
    public void Groups_and_attributes_are_the_labels_and_the_assignments()
    {
        FathomConfiguration configuration = Configuration(Estate());
        SnmpTargetOptions core = configuration.Environments["acme"].Scopes["east"].Targets.Values.First();

        Assert.Equal("core", core.Tags["role"]);
        Assert.Equal(string.Empty, core.Tags["poe"]);
        Assert.Equal(string.Empty, core.Tags["critical"]);                                       // from fathom-tag-critical
        Assert.DoesNotContain("Domain Computers", core.Tags.Keys);                               // a group of the organisation's own is not Fathom's
        Assert.Equal(["ports", "system"], core.Variables.Select(v => v.Name));                    // its own, and dc-a's group, folded onto it
        Assert.Equal(["v3-only"], core.Policies);
    }

    /// <summary>USM identities are entries too: the security section is read where the organisation already keeps them.</summary>
    [Fact]
    public void Usm_users_come_from_the_directory()
    {
        FathomConfiguration configuration = Configuration(Estate());

        SnmpUserOptions user = Assert.Single(configuration.Security!.Users);
        Assert.Equal("ops", user.Name);
        Assert.Equal(AuthProtocol.HmacSha256, user.Auth);
        Assert.Equal(PrivProtocol.Aes128, user.Priv);
        Assert.Equal(SnmpVersion.V3, Named(configuration, "rtr-1").Version);
        Assert.Equal("ops", Named(configuration, "rtr-1").User!.UserName);                            // the environment named it, the directory declared it
    }

    /// <summary>
    /// <b>The plan and the estate are two layers of one configuration.</b> The watches and the policies are the
    /// monitoring team's and live in the file; the devices are the organisation's and live in the directory;
    /// the framework merges them, so neither has to know about the other.
    /// </summary>
    [Fact]
    public void A_file_keeps_the_ask_and_the_directory_brings_the_estate()
    {
        Fake directory = Estate();
        IConfigurationRoot configuration = new ConfigurationBuilder()
            .AddJsonStream(new MemoryStream(System.Text.Encoding.UTF8.GetBytes("""
                { "Fathom": {
                    "Watches": { "system": { "Where": "Object.Name == \"sysName.0\"" },
                                 "ports":  { "Where": "Object.Name == \"ifOperStatus\"" } },
                    "Policies": { "v3-only": { "When": "Version == \"V1\"", "Effect": "Deny" } } } }
                """)))
            .AddFathomDirectory(ldap => { ldap.Server = "adlds.example"; ldap.BaseDn = Base; ldap.Refresh = null; ldap.Directory = _ => directory; })
            .Build();

        FathomConfiguration bound = FathomConfiguration.Bind(configuration.GetSection(FathomConfiguration.Section));

        Assert.Equal(["ports", "system"], bound.Watches.Keys.Order(StringComparer.Ordinal));   // the file's
        Assert.Equal(["v3-only"], bound.Policies.Keys);
        Assert.Equal(["acme", "globex"], bound.Environments.Keys.Order(StringComparer.Ordinal));   // the directory's
        Assert.Equal(["ports", "system"], bound.Environments["acme"].Scopes["east"].Targets.Values.First().Variables.Select(v => v.Name));   // what each device pulls
    }

    // A wire that answers nothing: the tree is what is under test, not the devices.
    private sealed class Silent : ISnmpQueryable
    {
        public async IAsyncEnumerable<SnmpVariableSample> GetAsync(IReadOnlyList<SnmpObjectReference> objects, [EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.Yield();
            yield break;
        }

        public IAsyncEnumerable<SnmpVariableSample> WalkAsync(SnmpObjectReference root, CancellationToken ct = default) => GetAsync([], ct);
    }

    /// <summary>The configuration a directory renders composes into the tree like any other: the same nodes, the same watches in force.</summary>
    [Fact]
    public async Task The_rendered_configuration_composes_into_the_tree()
    {
        Fake directory = Estate();
        directory.Entries.Add(Entry($"CN=ports,OU=Watches,{Base}", ("objectClass", "fathomWatchDefinition"), ("fathomObject", "ifTable")));
        IConfigurationRoot configuration = new ConfigurationBuilder()
            .AddJsonStream(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(Plan)))
            .AddFathomDirectory(ldap => { ldap.Server = "adlds.example"; ldap.BaseDn = Base; ldap.Refresh = null; ldap.Directory = _ => directory; })
            .Build();

        await using FathomEnvironments root = FathomEnvironments.Build(configuration.GetSection(FathomConfiguration.Section), channels: _ => new Silent());

        Assert.Equal(["acme", "globex"], root.Scopes.OfType<FathomEnvironment>().Select(e => e.Name).Order(StringComparer.Ordinal));
        Assert.Equal(4, root.Targets.Count);
        IFathomTargetNode core = root["acme"]["east"]["core-1"];
        Assert.Equal(["ports", "system"], core.Pulls.Select(p => p.Name).Order(StringComparer.Ordinal));   // its own, and the OU's group
        Assert.Equal("acme-ro", core.Target.Community.Reveal());
    }

    /// <summary>
    /// The directory is followed: a device added to an OU appears, the reload token fires, and a read that
    /// changed nothing fires nothing — the estate does not churn because a server answered in another order.
    /// </summary>
    [Fact]
    public void A_changed_directory_reloads_and_an_unchanged_one_does_not()
    {
        Fake directory = Estate();
        var clock = new FakeTimeProvider();
        IConfigurationRoot configuration = new ConfigurationBuilder()
            .AddJsonStream(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(Plan)))
            .AddFathomDirectory(ldap =>
            {
                ldap.Server = "adlds.example";
                ldap.BaseDn = Base;
                ldap.Refresh = TimeSpan.FromMinutes(1);
                ldap.Clock = clock;
                ldap.Directory = _ => directory;
            }).Build();

        int reloads = 0;
        ChangeToken.OnChange(configuration.GetReloadToken, () => reloads++);
        Assert.Equal(4, FathomConfiguration.Bind(configuration.GetSection(FathomConfiguration.Section)).Environments.Values.Sum(Devices));

        clock.Advance(TimeSpan.FromMinutes(1));                                                  // nothing changed
        Assert.Equal(0, reloads);
        Assert.Equal(2, directory.Searches);

        directory.Entries.Add(Entry($"CN=core-3,OU=dc-a,OU=east,OU=acme,{Base}", ("objectClass", "fathomDevice"), ("fathomAddress", "10.40.0.3")));
        clock.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(1, reloads);
        FathomConfiguration bound = FathomConfiguration.Bind(configuration.GetSection(FathomConfiguration.Section));
        Assert.Equal(["core-1", "core-2", "core-3"], bound.Environments["acme"].Scopes["east"].Targets.Keys);

        static int Devices(FathomEnvironmentOptions environment)
        {
            int count = environment.Targets.Count;
            foreach (FathomScopeOptions scope in Descend(environment)) count += scope.Targets.Count;
            return count;

            static IEnumerable<FathomScopeOptions> Descend(IFathomScopeWords level)
                => level.Scopes.Values.Concat(level.Scopes.Values.SelectMany(Descend));
        }
    }

    /// <summary>A directory that stops answering leaves the estate as it was; the first read is different, because a plan nobody could read is not an empty plan.</summary>
    [Fact]
    public void A_directory_that_stops_answering_leaves_the_estate_standing()
    {
        var clock = new FakeTimeProvider();
        Fake directory = Estate();
        bool broken = false;
        var provider = new FakeLoggerProvider();
        IConfigurationRoot configuration = new ConfigurationBuilder()
            .AddJsonStream(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(Plan)))
            .AddFathomDirectory(ldap =>
            {
                ldap.Server = "adlds.example";
                ldap.BaseDn = Base;
                ldap.Refresh = TimeSpan.FromMinutes(1);
                ldap.Clock = clock;
                ldap.Loggers = new LoggerFactory([provider]);
                ldap.Directory = _ => broken ? throw new InvalidOperationException("the directory is down") : directory;
            }).Build();
        Assert.Equal(4, FathomConfiguration.Bind(configuration.GetSection(FathomConfiguration.Section)).Environments.Count + 2);

        broken = true;
        clock.Advance(TimeSpan.FromMinutes(1));

        FathomConfiguration bound = FathomConfiguration.Bind(configuration.GetSection(FathomConfiguration.Section));
        Assert.Equal(["acme", "globex"], bound.Environments.Keys.Order(StringComparer.Ordinal));
        FakeLogRecord said = Assert.Single(provider.Collector.GetSnapshot(), r => r.Id.Id == 1702);
        Assert.Equal("the directory is down", said.Exception?.Message);

        InvalidOperationException first = Assert.Throws<InvalidOperationException>(() => new ConfigurationBuilder()
            .AddFathomDirectory(ldap => { ldap.Server = "adlds.example"; ldap.BaseDn = Base; ldap.Directory = _ => throw new InvalidOperationException("the directory is down"); })
            .Build());
        Assert.Equal("the directory is down", first.Message);
    }

    /// <summary>An entry with no address is not a device, and says so rather than composing as one that can never answer.</summary>
    [Fact]
    public void An_entry_with_no_address_is_left_out()
    {
        var directory = new Fake();
        directory.Entries.Add(Entry($"OU=acme,{Base}", ("objectClass", "organizationalUnit")));
        directory.Entries.Add(Entry($"CN=ghost,OU=acme,{Base}", ("objectClass", "fathomDevice")));
        directory.Entries.Add(Entry($"CN=real,OU=acme,{Base}", ("objectClass", "fathomDevice"), ("fathomAddress", "10.0.0.1")));
        var provider = new FakeLoggerProvider();

        FathomConfiguration configuration = Configuration(directory, ldap => ldap.Loggers = new LoggerFactory([provider]));

        Assert.Equal("real", Assert.Single(configuration.Environments["acme"].Targets).Key);
        FakeLogRecord said = Assert.Single(provider.Collector.GetSnapshot(), r => r.Id.Id == 1701);
        Assert.Contains(said.StructuredState!, pair => pair.Key == "Dn" && pair.Value == $"CN=ghost,OU=acme,{Base}");
    }

    /// <summary>The identities, as the engine asks for them: the same dictionary until the directory changes, so nothing re-localises for nothing.</summary>
    [Fact]
    public void The_user_store_reads_the_directory_and_holds_what_it_read()
    {
        Fake directory = Estate();
        var store = new LdapUsmUserStore(new LdapDirectoryOptions { Server = "adlds.example", BaseDn = Base, Directory = _ => directory });

        IReadOnlyDictionary<string, UsmUser> users = store.GetUsers();
        Assert.Equal("ops", Assert.Single(users).Key);
        Assert.Equal(AuthProtocol.HmacSha256, users["ops"].Auth);
        Assert.Equal(PrivProtocol.Aes128, users["ops"].Priv);
        Assert.Same(users, store.GetUsers());                                                    // read again, unchanged: the same reference

        directory.Entries.Add(Entry($"CN=readonly,OU=Identities,{Base}", ("objectClass", "fathomUsmUser"), ("fathomAuthProtocol", "HmacSha1"), ("fathomAuthPassword", "readonly-passphrase")));
        IReadOnlyDictionary<string, UsmUser> after = store.GetUsers();
        Assert.NotSame(users, after);
        Assert.Equal(["ops", "readonly"], after.Keys.Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// <b>A name no definition carries is the object it names.</b> <c>fathom-watch-system</c> pulls the system group with
    /// nothing defined first; a name the MIB does not know is a mistake in the directory, refused naming it when the tree
    /// is composed rather than silently pulling nothing.
    /// </summary>
    [Fact]
    public async Task A_group_naming_no_definition_pulls_the_object_and_an_unknown_one_is_refused()
    {
        var directory = new Fake();
        directory.Entries.Add(Entry($"OU=acme,{Base}", ("objectClass", "organizationalUnit")));
        directory.Entries.Add(Entry($"CN=core-1,OU=acme,{Base}", ("objectClass", "fathomDevice"), ("fathomAddress", "10.0.0.1"),
            ("memberOf", "CN=fathom-watch-system,OU=Groups,DC=acme,DC=local")));
        IConfigurationSection section = new ConfigurationBuilder()
            .AddFathomDirectory(ldap => { ldap.Server = "adlds.example"; ldap.BaseDn = Base; ldap.Refresh = null; ldap.Directory = _ => directory; })
            .Build().GetSection(FathomConfiguration.Section);

        await using (FathomEnvironments root = FathomEnvironments.Build(section, channels: _ => new Silent()))
            Assert.Equal(["system"], root["acme"].Targets["core-1"].Pulls.Select(pull => pull.Name));

        directory.Entries[1] = Entry($"CN=core-1,OU=acme,{Base}", ("objectClass", "fathomDevice"), ("fathomAddress", "10.0.0.1"),
            ("memberOf", "CN=fathom-watch-nonesuch,OU=Groups,DC=acme,DC=local"));
        Exception refused = Assert.ThrowsAny<Exception>(() => FathomEnvironments.Build(new ConfigurationBuilder()
            .AddFathomDirectory(ldap => { ldap.Server = "adlds.example"; ldap.BaseDn = Base; ldap.Refresh = null; ldap.Directory = _ => directory; })
            .Build().GetSection(FathomConfiguration.Section), channels: _ => new Silent()));
        Assert.Contains("nonesuch", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>A distinguished name says where an entry is, escapes and all.</summary>
    [Theory]
    [InlineData("CN=core-1,OU=dc-a,OU=east,OU=acme,OU=Fathom,DC=acme,DC=local", "east,dc-a", "core-1")]
    [InlineData("CN=edge,OU=acme,OU=Fathom,DC=acme,DC=local", "", "edge")]
    [InlineData("CN=Smith\\, John,OU=acme,OU=Fathom,DC=acme,DC=local", "", "Smith, John")]
    [InlineData("CN=a\\2Cb,OU=x,OU=acme,OU=Fathom,DC=acme,DC=local", "x", "a,b")]
    [InlineData("CN=op\\C3\\A9rateur,OU=acme,OU=Fathom,DC=acme,DC=local", "", "opérateur")]   // RFC 4514 §2.4: hex pairs are UTF-8 octets
    public void A_distinguished_name_is_a_path(string dn, string path, string name)
    {
        Assert.Equal(path.Length == 0 ? [] : path.Split(','), LdapNames.PathUnder(dn, "OU=acme,OU=Fathom,DC=acme,DC=local"));
        Assert.Equal(name, LdapNames.RdnValue(dn));
    }

    /// <summary>A server, however an operator writes one.</summary>
    [Theory]
    [InlineData("adlds.example", "adlds.example", 389, false)]
    [InlineData("adlds.example:3268", "adlds.example", 3268, false)]
    [InlineData("ldap://adlds.example", "adlds.example", 389, false)]
    [InlineData("ldaps://adlds.example", "adlds.example", 636, true)]
    [InlineData("ldaps://adlds.example:1636", "adlds.example", 1636, true)]
    [InlineData("[2001:db8::1]:389", "2001:db8::1", 389, false)]
    public void A_server_is_read_however_it_is_written(string server, string host, int port, bool ldaps)
        => Assert.Equal((host, port, ldaps), LdapDirectoryOptions.Endpoint(server));

    /// <summary>A cleartext bind that would carry a password is refused where it is configured, not discovered on the wire.</summary>
    [Fact]
    public void A_password_over_a_cleartext_socket_is_refused()
    {
        var options = new LdapDirectoryOptions { Server = "adlds.example", BaseDn = Base, Tls = LdapTls.None, BindDn = "CN=fathom,OU=Service,DC=acme,DC=local", BindPassword = "secret" };

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(options.Open);

        Assert.Contains("AllowCleartextPassword", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// <b>How the server's certificate is judged is the operator's to say, and the default says nothing.</b>
    /// The platform's own answer — the host trust store — is what composes; a caller's delegate, a named CA
    /// and the blanket accept are the three ways to say otherwise, in that order of precedence.
    /// </summary>
    /// <remarks>
    /// Stated over the judgement rather than over a live handshake, because the property is which answer
    /// wins: a directory behind a private CA must be reachable by naming the CA where the server is named,
    /// rather than by installing it machine-wide, and a lab must be able to say so in one word that reads as
    /// what it is.
    /// </remarks>
    [Fact]
    public void The_default_leaves_the_platforms_own_judgement_of_a_server_certificate_alone()
        => Assert.Null(Judgement(new LdapDirectoryOptions()));

    /// <summary>A lab's word: any certificate, and the option is named so the reader knows that is what it means.</summary>
    [Fact]
    public void Allowing_an_untrusted_server_certificate_accepts_one()
    {
        Func<X509Certificate2, bool> judge = Assert.IsType<Func<X509Certificate2, bool>>(
            Judgement(new LdapDirectoryOptions { AllowUntrustedServerCertificate = true }));

        Assert.True(judge(SelfSigned()));
    }

    /// <summary>A caller's own rule is the last word, above either configuration-side option.</summary>
    [Fact]
    public void A_callers_own_rule_beats_the_blanket_accept()
    {
        object? judge = Judgement(new LdapDirectoryOptions
        {
            AllowUntrustedServerCertificate = true,
            ValidateServerCertificate = _ => false,
        });

        Assert.False(Assert.IsType<Func<X509Certificate2, bool>>(judge)(SelfSigned()));
    }

    /// <summary>
    /// A named CA <i>replaces</i> the trust store for this connection rather than adding to it: a certificate
    /// that does not chain to the named authority is refused even if the host would have trusted it.
    /// </summary>
    [Fact]
    public void A_named_authority_is_the_only_one_that_counts()
    {
        using X509Certificate2 authority = SelfSigned("CN=fathom-test-ca");
        string file = Path.Combine(Path.GetTempPath(), $"fathom-ca-{Guid.NewGuid():N}.cer");
        File.WriteAllBytes(file, authority.Export(X509ContentType.Cert));
        try
        {
            Func<X509Certificate2, bool> judge = Assert.IsType<Func<X509Certificate2, bool>>(
                Judgement(new LdapDirectoryOptions { CaCertificateFile = file }));

            Assert.False(judge(SelfSigned("CN=somebody-else")));     // a stranger, however well-formed
        }
        finally { File.Delete(file); }
    }

    /// <summary>
    /// <b>The named authority vouches for the issuer; the name vouches for the server</b> (design review TLS-03).
    /// A chain to the named CA was the whole test, so any certificate that CA ever issued (a printer's, a laptop's)
    /// could stand in for the directory that supplies USM credentials and receives the bind password.
    /// </summary>
    [Fact]
    public void A_named_authority_does_not_vouch_for_another_hosts_certificate()
    {
        using var caKey = System.Security.Cryptography.RSA.Create(2048);
        var caRequest = new CertificateRequest("CN=fathom-test-ca", caKey, System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.RSASignaturePadding.Pkcs1);
        caRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: true, hasPathLengthConstraint: false, 0, critical: true));
        using X509Certificate2 authority = caRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));

        X509Certificate2 Issued(string host, byte serial)
        {
            using var key = System.Security.Cryptography.RSA.Create(2048);
            var request = new CertificateRequest($"CN={host}", key, System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.RSASignaturePadding.Pkcs1);
            var names = new SubjectAlternativeNameBuilder();
            names.AddDnsName(host);
            request.CertificateExtensions.Add(names.Build());
            return request.Create(authority, DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(12), [serial]);
        }

        string file = Path.Combine(Path.GetTempPath(), $"fathom-ca-{Guid.NewGuid():N}.cer");
        File.WriteAllBytes(file, authority.Export(X509ContentType.Cert));
        try
        {
            Func<X509Certificate2, bool> judge = Assert.IsType<Func<X509Certificate2, bool>>(
                Judgement(new LdapDirectoryOptions { CaCertificateFile = file }));
            using X509Certificate2 directory = Issued("adlds.example", 1);
            using X509Certificate2 printer = Issued("printer-3.example", 2);

            Assert.True(judge(directory));
            Assert.False(judge(printer));
        }
        finally { File.Delete(file); }
    }

    /// <summary>The private judgement the connection wires, reached the way the connection reaches it.</summary>
    private static object? Judgement(LdapDirectoryOptions options, string host = "adlds.example")
        => typeof(LdapConnectionDirectory)
            .GetMethod("Judge", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .Invoke(null, [options, host]);

    private static X509Certificate2 SelfSigned(string subject = "CN=adlds.example")
    {
        using var key = System.Security.Cryptography.RSA.Create(2048);
        var request = new CertificateRequest(subject, key, System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.RSASignaturePadding.Pkcs1);
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
    }

    /// <summary>
    /// <b>A passphrase need never be written into a plan.</b> The configuration names the user its devices are read
    /// as; the directory holds what that user is; the device composes with the credential either way.
    /// </summary>
    [Fact]
    public async Task A_device_is_composed_with_a_credential_only_the_directory_holds()
    {
        Fake directory = Estate();
        await using FathomContext context = FathomContext.From(
            new FathomConfiguration().Environment("lab", lab => lab.Target("rtr-1", "10.50.0.1", t => t.WithVersion(SnmpVersion.V3).WithUser("ops"))),
            services => services.AddSnmpDirectoryUsers(ldap =>
            {
                ldap.Server = "adlds.example";
                ldap.BaseDn = Base;
                ldap.Directory = _ => directory;
            }));

        SnmpTarget target = Assert.Single(context.Environments.Targets.Select(node => node.Target));

        Assert.Null(context.Options.Security);                                               // the configuration declares no user at all
        Assert.Equal("ops", target.User!.UserName);
        Assert.Equal(AuthProtocol.HmacSha256, target.User.Auth);
        Assert.Equal(PrivProtocol.Aes128, target.User.Priv);
    }

    /// <summary>A user the configuration declares is the one used: the plan is the nearer of the two, so a local override stands.</summary>
    [Fact]
    public async Task A_user_the_configuration_declares_beats_the_directorys()
    {
        Fake directory = Estate();
        await using FathomContext context = FathomContext.From(
            new FathomConfiguration()
                .WithSecurity(security => security.Users.Add(new SnmpUserOptions { Name = "ops", Auth = AuthProtocol.HmacSha1, AuthPassword = "local-override" }))
                .Environment("lab", lab => lab.Target("rtr-1", "10.50.0.1", t => t.WithVersion(SnmpVersion.V3).WithUser("ops"))),
            services => services.AddSnmpDirectoryUsers(ldap => { ldap.Server = "adlds.example"; ldap.BaseDn = Base; ldap.Directory = _ => directory; }));

        Assert.Equal(AuthProtocol.HmacSha1, Assert.Single(context.Environments.Targets.Select(node => node.Target)).User!.Auth);
    }

    /// <summary>
    /// <b>Who may read what, from the directory.</b> A group whose name marks it is a VACM group: its own
    /// attributes are the view, the communities that stand for it are on it, and a USM user joins by the same
    /// back-link that assigns a watch to a device.
    /// </summary>
    [Fact]
    public void Vacm_groups_come_from_directory_groups()
    {
        var directory = new Fake();
        directory.Entries.AddRange(
        [
            Entry($"CN=fathom-vacm-readers,OU=Groups,{Base}", ("objectClass", "groupOfNames"), ("objectClass", "fathomVacmGroup"),
                ("fathomView", "system"), ("fathomView", "ifTable"), ("fathomViewExclude", "ifPhysAddress"), ("fathomCommunity", "public")),
            Entry($"CN=fathom-vacm-admins,OU=Groups,{Base}", ("objectClass", "groupOfNames"), ("objectClass", "fathomVacmGroup"),
                ("fathomView", "1.3.6.1.2.1"), ("fathomVacmWrite", "TRUE"), ("fathomCommunity", "private")),
            Entry($"CN=ops,OU=Identities,{Base}", ("objectClass", "fathomUsmUser"), ("fathomAuthProtocol", "HmacSha256"), ("fathomAuthPassword", "ops-passphrase"),
                ("memberOf", $"CN=fathom-vacm-readers,OU=Groups,{Base}")),
        ]);

        Vacm vacm = LdapVacm.Read(new LdapDirectoryOptions { Server = "adlds.example", BaseDn = Base, Directory = _ => directory });

        Assert.Equal("readers", vacm.GroupFor(3, "ops"));                                    // the USM user, by membership
        Assert.Equal("readers", vacm.GroupFor(2, "public"));                                 // the community, listed on the group
        Assert.Equal("admins", vacm.GroupFor(2, "private"));
        Assert.Equal(("readers", null, null), vacm.AccessFor("readers"));                    // read-only unless the group says otherwise
        Assert.Equal(("admins", "admins", null), vacm.AccessFor("admins"));
        Assert.True(vacm.InView("readers", Oid.Parse("1.3.6.1.2.1.1.5.0")));                 // sysName, in the system view
        Assert.False(vacm.InView("readers", Oid.Parse("1.3.6.1.2.1.2.2.1.6.1")));            // ifPhysAddress, carved out
        Assert.False(vacm.InView("readers", Oid.Parse("1.3.6.1.2.1.25.1.1.0")));             // hrSystemUptime, outside every view
    }

    /// <summary>
    /// <b>A key rather than a passphrase.</b> RFC 3414 splits derivation at Ku, so a directory can hold the
    /// digest and never the passphrase — and the credential it produces is the same one.
    /// </summary>
    [Fact]
    public void A_user_may_carry_a_key_instead_of_a_passphrase()
    {
        byte[] engineId = [0x80, 0x00, 0x1f, 0x88, 0x04, 0x6f, 0x70, 0x73];
        UsmUser fromPassphrase = UsmUsers.Define("ops", define => define.WithAuth(AuthProtocol.HmacSha256, "auth-passphrase").WithPriv(PrivProtocol.Aes128, "priv-passphrase"));
        string authKu = Convert.ToHexString(UsmCrypto.Ku(AuthProtocol.HmacSha256, "auth-passphrase"));
        string privKu = Convert.ToHexString(UsmCrypto.Ku(AuthProtocol.HmacSha256, "priv-passphrase"));

        var directory = new Fake();
        directory.Entries.Add(Entry($"CN=ops,OU=Identities,{Base}", ("objectClass", "fathomUsmUser"),
            ("fathomAuthProtocol", "HmacSha256"), ("fathomAuthKey", authKu),
            ("fathomPrivProtocol", "Aes128"), ("fathomPrivKey", privKu)));
        var store = new LdapUsmUserStore(new LdapDirectoryOptions { Server = "adlds.example", BaseDn = Base, Directory = _ => directory });

        UsmUser fromKey = store.GetUsers()["ops"];

        Assert.True(fromKey.AuthPassword.IsEmpty);                                            // the passphrase is nowhere
        Assert.Equal(fromPassphrase.LocalizedAuthKey(engineId), fromKey.LocalizedAuthKey(engineId));
        Assert.Equal(fromPassphrase.LocalizedPrivKey(engineId), fromKey.LocalizedPrivKey(engineId));
    }

    /// <summary>A certificate bind proves who you are through TLS, so it is refused without it.</summary>
    [Fact]
    public void A_certificate_bind_without_tls_is_refused()
    {
        var options = new LdapDirectoryOptions { Server = "adlds.example", BaseDn = Base, Authentication = LdapAuthentication.Certificate, Tls = LdapTls.None };

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(options.Open);

        Assert.Contains("TLS handshake", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// <b>Both ends of a v3 exchange, from the directory.</b> The agent verifies against the identity the
    /// directory holds and the client authenticates with the same one, and neither the configuration nor the code
    /// carries a passphrase. This is what "LDAP authentication for our agents" can actually mean: USM proves
    /// possession of a key against this engine, and the directory is where the key lives.
    /// </summary>
    [Fact]
    public async Task An_agent_verifies_a_v3_request_against_an_identity_the_directory_holds()
    {
        Fake directory = Estate();                                                            // holds CN=ops with HmacSha256 + Aes128
        SnmpVariableSet served = SnmpVariableSet.From(
            [new Varbind(Oid.Parse("1.3.6.1.2.1.1.5.0"), SnmpValue.OctetString("sim-1"u8.ToArray()))], SnmpMib.Default);

        await using FathomContext context = FathomContext.From(
            new FathomConfiguration().Agent("sim", agent =>
            {
                agent.Bind = "127.0.0.1:0";
                agent.EngineId = "80001F88046F7073";                                          // stable, as an engine ID must be
            }),
            services =>
            {
                services.AddSnmpAgent("sim", _ => new SnmpAgent(served));
                services.AddSnmpDirectoryUsers(ldap => { ldap.Server = "adlds.example"; ldap.BaseDn = Base; ldap.Directory = _ => directory; });
            });

        ISnmpListener listener = context.Agents.Create("sim");                                // bound: now we know the port
        context.Set("Environments:lab:Targets:sim-1", new Dictionary<string, object?>
        {
            ["Address"] = listener.EndPoint.ToString(),
            ["Version"] = "V3",
            ["User"] = "ops",
        });

        SnmpVariableSample read = await context.Environments["lab"].Targets["sim-1"].GetAsync(["sysName.0"]).FirstAsync();

        Assert.Equal("sim-1", read.Value.As<string>());
        Assert.Null(context.Options.Security);                                                // no passphrase in the configuration, either side
    }
}
