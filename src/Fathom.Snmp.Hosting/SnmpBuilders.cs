// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.DependencyInjection;

namespace Fathom;

/// <summary>
/// <b>SNMP, being composed</b> — what <c>AddSnmp</c> returns, so the verbs that shape every client attach to it:
/// <c>services.AddSnmp().AddClient&lt;AcmeFanMib.Client&gt;().ConfigureChannelDefaults(c =&gt; c.AsReadOnly())</c>.
/// </summary>
/// <remarks>
/// <c>IHttpClientBuilder</c>'s shape without a name, because the name is the device's and comes with the key a client is
/// injected by; every verb is an extension writing the one options graph.
/// </remarks>
public interface ISnmpBuilder
{
    /// <summary>The collection SNMP is registered in.</summary>
    IServiceCollection Services { get; }
}

/// <summary>
/// <b>One named agent, being composed.</b> What <c>AddSnmpAgent</c> returns, so the verbs that shape that agent
/// — <c>AddVacm</c>, <c>RequireCommunity</c>, <c>AddDecorator</c> — attach to <i>it</i> and never to whichever
/// agent happened to be registered last.
/// </summary>
/// <remarks>
/// <c>IHttpClientBuilder</c> verbatim: a <see cref="Name"/> and the <see cref="Services"/> it writes to, and
/// nothing else. Every verb is an extension that writes this name's row of the one options graph, so the state
/// is container-held and inspectable, and a builder of your own gets the whole vocabulary for free
/// (CONVENTIONS §6).
/// </remarks>
public interface ISnmpAgentBuilder
{
    /// <summary>The agent's name — its key under <c>Agents</c>.</summary>
    string Name { get; }

    /// <summary>The collection the agent is registered in.</summary>
    IServiceCollection Services { get; }
}

/// <summary>
/// <b>One device declared in code, being composed</b> — what <c>AddSnmpTarget</c> returns. A decorator added here wraps
/// the channels to this device only; <c>ConfigureChannelDefaults</c> stays the verb for every channel.
/// </summary>
public interface ISnmpTargetBuilder
{
    /// <summary>The device's name — its key under <c>Targets</c>, and the key an <c>ISnmpChannel</c> is injected by.</summary>
    string Name { get; }

    /// <summary>The collection the device is registered in.</summary>
    IServiceCollection Services { get; }
}

/// <summary><b>One named notification receiver, being composed</b> — what <c>AddSnmpNotificationReceiver</c> returns.</summary>
public interface ISnmpNotificationReceiverBuilder
{
    /// <summary>The receiver's name — its key under <c>Receivers</c>.</summary>
    string Name { get; }

    /// <summary>The collection the receiver is registered in.</summary>
    IServiceCollection Services { get; }
}

internal sealed record SnmpBuilder(IServiceCollection Services) : ISnmpBuilder;

internal sealed record SnmpAgentBuilder(string Name, IServiceCollection Services) : ISnmpAgentBuilder;

internal sealed record SnmpTargetBuilder(string Name, IServiceCollection Services) : ISnmpTargetBuilder;

/// <summary>
/// That <typeparamref name="TClient"/>'s module has joined the container's MIB — ASP.NET Core's marker-service idiom, so
/// a hundred named clients of one module fold it in once. Never resolved.
/// </summary>
/// <typeparam name="TClient">The module client.</typeparam>
internal sealed class MibClientRegistration<TClient>;

/// <summary>A device declared together with the client that reads it: what the client means when it is injected by its type alone.</summary>
/// <typeparam name="TClient">The module client.</typeparam>
/// <param name="Name">The device's name.</param>
internal sealed record MibClientDevice<TClient>(string Name);

internal sealed record SnmpNotificationReceiverBuilder(string Name, IServiceCollection Services) : ISnmpNotificationReceiverBuilder;

/// <summary>
/// The names registered in code, per kind, so a name reused for a <i>different</i> thing throws where it is
/// written — and reused for the same thing accumulates configuration, as <c>AddHttpClient</c> does.
/// </summary>
internal sealed class FathomRegisteredNames
{
    private readonly Dictionary<(string Kind, string Name), object> _registered = [];

    /// <summary>The one instance a collection carries, added on first use.</summary>
    public static FathomRegisteredNames In(IServiceCollection services)
    {
        if (services.FirstOrDefault(descriptor => descriptor.ServiceType == typeof(FathomRegisteredNames))?.ImplementationInstance is FathomRegisteredNames names)
            return names;
        names = new FathomRegisteredNames();
        services.AddSingleton(names);
        return names;
    }

    /// <summary>Record <paramref name="what"/> under <paramref name="name"/>, refusing a different thing under a name already taken.</summary>
    public void Claim(string kind, string name, object what)
    {
        (string, string) key = (kind, name.ToUpperInvariant());
        if (_registered.TryGetValue(key, out object? existing) && !ReferenceEquals(existing, what))
            throw new InvalidOperationException(
                $"an {kind} named '{name}' is already registered with something else to serve; a name means one {kind}. "
                + $"Configure the existing one through the builder AddSnmpAgent returned, or choose another name.");
        _registered[key] = what;
    }
}

/// <summary>The verbs that shape SNMP as a whole: the module clients it injects, and what wraps every channel.</summary>
public static class SnmpBuilderExtensions
{
    /// <summary>
    /// <b>A module's client, injected by a device's name</b>: <c>[FromKeyedServices("fan-1")] AcmeFanMib.Client</c> is the
    /// client of the device <c>fan-1</c> means — a target the configuration declares, the tree's own when there is a
    /// tree. The container's MIB learns the module, so a configuration and the shell name its objects too.
    /// </summary>
    /// <remarks>
    /// One client per name for the container's life, over the keyed channel of that name: a view that owns nothing and
    /// follows a reload, as a typed <c>HttpClient</c> is a cheap face over the handler the factory keeps. A name that means
    /// two devices, or none, is refused at resolution.
    /// </remarks>
    /// <typeparam name="TClient">The generated client: <c>AcmeFanMib.Client</c>.</typeparam>
    /// <param name="builder">SNMP.</param>
    public static ISnmpBuilder AddClient<TClient>(this ISnmpBuilder builder)
        where TClient : MibClient, IMibClient<TClient>
    {
        ArgumentNullException.ThrowIfNull(builder);
        IServiceCollection services = builder.Services;
        // The module joins the container's MIB once, however often its client is registered: a fold of the corpus is
        // the cost, and the merge law makes a second fold of the same module the first.
        if (services.Any(descriptor => descriptor.ServiceType == typeof(MibClientRegistration<TClient>))) return builder;
        services.AddSingleton<MibClientRegistration<TClient>>();
        services.AddSnmpMib(mib => mib.With(TClient.Definition));
        services.AddKeyedSingleton(KeyedService.AnyKey, static (provider, key) => TClient.Create(provider.GetRequiredKeyedService<ISnmpChannel>(key)));
        services.AddSingleton(static provider => Only<TClient>(provider));
        return builder;
    }

    // By type alone, a client is the one device declared with it. Many devices implement one module, so with any other
    // number the type does not say which, and the message says how to.
    private static TClient Only<TClient>(IServiceProvider provider) where TClient : MibClient, IMibClient<TClient>
    {
        string[] declared = [.. provider.GetServices<MibClientDevice<TClient>>().Select(device => device.Name).Distinct(StringComparer.OrdinalIgnoreCase)];
        string client = $"{typeof(TClient).DeclaringType?.Name}.{typeof(TClient).Name}";
        return declared is [string only]
            ? provider.GetRequiredKeyedService<TClient>(only)
            : throw new InvalidOperationException(
                $"{client} was asked for by type, and {(declared.Length == 0 ? "no device was declared with it" : $"{declared.Length} devices were declared with it ({string.Join(", ", declared)})")}. "
                + $"Name the device: [FromKeyedServices(\"{(declared.Length == 0 ? "core-1" : declared[0])}\")] {client}{(declared.Length == 0 ? $", or declare its one device: AddSnmpClient<{client}>(name, address)" : "")}");
    }

    /// <summary>
    /// Wrap every channel SNMP mints in <paramref name="decorate"/> — <c>ConfigureHttpClientDefaults</c>'s place. Applied
    /// first-registered-outermost, so registration reads top-down along the request's path.
    /// </summary>
    /// <param name="builder">SNMP.</param>
    /// <param name="decorate">What to wrap each channel in: <c>c =&gt; c.AsReadOnly()</c>.</param>
    public static ISnmpBuilder ConfigureChannelDefaults(this ISnmpBuilder builder, Func<ISnmpChannel, ISnmpChannel> decorate)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(decorate);
        builder.Services.Configure<FathomConfiguration>(options => options.ChannelDecorators.Add(decorate));
        return builder;
    }
}

/// <summary>The verbs that shape one named agent.</summary>
public static class SnmpAgentBuilderExtensions
{
    /// <summary>
    /// Wrap this agent in <paramref name="decorate"/> — the agent side of the channel's decorator rule
    /// (CONVENTIONS §1). Applied in registration order around what <c>AddSnmpAgent</c> supplied, inside the
    /// configuration's community check, so a request is authenticated before any decorator sees it.
    /// </summary>
    /// <param name="builder">The agent.</param>
    /// <param name="decorate">What to wrap it in, given the container.</param>
    public static ISnmpAgentBuilder AddDecorator(this ISnmpAgentBuilder builder, Func<IServiceProvider, ISnmpAgent, ISnmpAgent> decorate)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(decorate);
        return Declare(builder, agent => agent.Decorators.Add(decorate));
    }

    /// <summary>Wrap this agent in <paramref name="decorate"/>.</summary>
    /// <param name="builder">The agent.</param>
    /// <param name="decorate">What to wrap it in.</param>
    public static ISnmpAgentBuilder AddDecorator(this ISnmpAgentBuilder builder, Func<ISnmpAgent, ISnmpAgent> decorate)
    {
        ArgumentNullException.ThrowIfNull(decorate);
        return builder.AddDecorator((_, agent) => decorate(agent));
    }

    /// <summary>
    /// <b>View-based access control (RFC 3415) for this agent.</b> The views name objects the way every builder
    /// does — <c>"system"</c>, <c>mib["ifTable"]</c>, a selection's <c>ToRefs()</c> — and the names resolve through
    /// the MIB the container holds, so a module added with <c>AddMibDirectory</c> is nameable here with no
    /// <c>ResolveSubtreesWith</c>.
    /// </summary>
    /// <param name="builder">The agent.</param>
    /// <param name="configure">The communities, users, views and grants.</param>
    public static ISnmpAgentBuilder AddVacm(this ISnmpAgentBuilder builder, Action<Vacm> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        return builder.AddVacm(provider =>
        {
            SnmpMib mib = provider.GetService<SnmpMib>() ?? SnmpMib.Default;
            Vacm vacm = new Vacm().ResolveSubtreesWith(name => mib.Resolve(name).ToOid());
            configure(vacm);
            return vacm;
        });
    }

    /// <summary>View-based access control for this agent, from a <see cref="Vacm"/> built elsewhere — a directory, a file.</summary>
    /// <param name="builder">The agent.</param>
    /// <param name="vacm">Where the configuration comes from, given the container.</param>
    public static ISnmpAgentBuilder AddVacm(this ISnmpAgentBuilder builder, Func<IServiceProvider, Vacm> vacm)
    {
        ArgumentNullException.ThrowIfNull(vacm);
        return builder.AddDecorator((provider, inner) => new VacmAgent(inner, vacm(provider)));
    }

    /// <summary>Who may read this agent: a request carrying any other community is answered with silence (RFC 3584).</summary>
    /// <param name="builder">The agent.</param>
    /// <param name="community">The community.</param>
    public static ISnmpAgentBuilder RequireCommunity(this ISnmpAgentBuilder builder, string community)
    {
        ArgumentException.ThrowIfNullOrEmpty(community);
        return Declare(builder, agent => agent.Community = community);
    }

    /// <summary>
    /// The community a request from <paramref name="network"/> must carry (<c>10.0.0.0/8</c>); the longest
    /// matching prefix wins, and a request from no listed network is left to the agent's own community.
    /// </summary>
    /// <param name="builder">The agent.</param>
    /// <param name="network">The source network, in CIDR notation.</param>
    /// <param name="community">The community it must carry.</param>
    public static ISnmpAgentBuilder RequireCommunity(this ISnmpAgentBuilder builder, string network, string community)
    {
        ArgumentException.ThrowIfNullOrEmpty(network);
        ArgumentException.ThrowIfNullOrEmpty(community);
        if (!System.Net.IPNetwork.TryParse(network, out _))
            throw new ArgumentException($"'{network}' is not a network in CIDR notation (10.0.0.0/8, 2001:db8::/32)", nameof(network));
        return Declare(builder, agent => agent.Communities[network] = community);
    }

    private static ISnmpAgentBuilder Declare(ISnmpAgentBuilder builder, Action<SnmpAgentOptions> write)
    {
        ArgumentNullException.ThrowIfNull(builder);
        string name = builder.Name;
        builder.Services.Configure<FathomConfiguration>(options =>
        {
            if (!options.Agents.TryGetValue(name, out SnmpAgentOptions? agent))
                options.Agents[name] = agent = new SnmpAgentOptions();
            write(agent);
        });
        return builder;
    }
}

/// <summary>The verbs that shape one device declared in code.</summary>
public static class SnmpTargetBuilderExtensions
{
    /// <summary>
    /// Wrap the channels to this device in <paramref name="decorate"/>, after the decorators every channel gets — so
    /// registration reads top-down along the request's path. The tree's channel to it is wrapped too.
    /// </summary>
    /// <param name="builder">The device.</param>
    /// <param name="decorate">What to wrap each channel in, given the container (its MIB, its clock).</param>
    public static ISnmpTargetBuilder AddDecorator(this ISnmpTargetBuilder builder, Func<IServiceProvider, ISnmpChannel, ISnmpChannel> decorate)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(decorate);
        string name = builder.Name;
        builder.Services.Configure<FathomConfiguration>(options =>
        {
            if (!options.TargetDecorators.TryGetValue(name, out List<Func<IServiceProvider, ISnmpChannel, ISnmpChannel>>? mine))
                options.TargetDecorators[name] = mine = [];
            mine.Add(decorate);
        });
        return builder;
    }

    /// <summary>Wrap the channels to this device in <paramref name="decorate"/>.</summary>
    /// <param name="builder">The device.</param>
    /// <param name="decorate">What to wrap each channel in: <c>c => c.AsReadOnly()</c>.</param>
    public static ISnmpTargetBuilder AddDecorator(this ISnmpTargetBuilder builder, Func<ISnmpChannel, ISnmpChannel> decorate)
    {
        ArgumentNullException.ThrowIfNull(decorate);
        return builder.AddDecorator((_, channel) => decorate(channel));
    }
}
