// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom;
using Fathom.Snmp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Snippets.HowTo;

// docfx/articles/how-to/handlers-and-decorators.md: channel, node and agent decorators.
internal static class HandlersAndDecorators
{
    public static ISnmpChannel BuiltIn(ISnmpChannelFactory factory, SnmpTarget target)
    {
        #region handlers-and-decorators-built-in
        ISnmpChannel careful = factory.Create(target)
            .WithinSubtree("system", "ifTable")          // refuses anything outside
            .AsReadOnly();                               // refuses SET
        #endregion
        return careful;
    }

    #region handlers-and-decorators-counting
    public sealed class Counting(ISnmpChannel inner) : SnmpChannelDecorator(inner)
    {
        public int Reads { get; private set; }

        public override IAsyncEnumerable<SnmpVariableSample> GetAsync(
            IReadOnlyList<SnmpObjectReference> objects, CancellationToken cancellationToken = default)
        {
            Reads++;
            return base.GetAsync(objects, cancellationToken);
        }
    }
    #endregion

    public static async Task CountingAsync(ISnmpChannelFactory factory, SnmpTarget target)
    {
        #region handlers-and-decorators-counting-read
        await using var counting = new Counting(factory.Create(target));
        await counting.ReadAsync(["sysName"]);
        Console.WriteLine(counting.Reads);              // prints: 1
        #endregion
    }

    public static void EveryChannel(IServiceCollection services)
    {
        #region handlers-and-decorators-every-channel
        services.AddFathom()
            .AddSnmpChannelDecorator(channel => new Counting(channel))
            .AddSnmpChannelDecorator(channel => channel.AsReadOnly());
        #endregion
    }

    public static async Task NodeAsync(FathomContext context, ILoggerFactory loggers)
    {
        #region handlers-and-decorators-node
        IFathomScope logged = context.Environments.Logged(loggers.CreateLogger("reads"));
        await foreach (SnmpVariableSample _ in logged["core-1"].GetAsync(["sysName"])) { }
        #endregion
    }

    public static void Agent(SnmpVariableSet values)
    {
        #region handlers-and-decorators-agent
        ISnmpAgent agent = new SnmpAgent(values, community: "public");

        ISnmpAgent viewed = agent.WithVacm(new Vacm()
            .AddCommunity("public", "readers")
            .AddView("systemOnly", view => view.Include("1.3.6.1.2.1.1"))
            .Grant("readers", readView: "systemOnly"));                          // VacmAgent: RFC 3415 views

        ISnmpAgent guarded = new SnmpNetworkCommunities(agent, new Dictionary<string, string>
        {
            ["10.0.0.0/8"] = "ops",
            ["0.0.0.0/0"] = "public",
        });                                                                       // a community per source network
        #endregion
    }
}
