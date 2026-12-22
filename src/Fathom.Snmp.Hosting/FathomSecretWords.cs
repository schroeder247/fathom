// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Fathom.Snmp;

namespace Fathom;

/// <summary>
/// Every secret word a configuration says, each with its key. Listed by hand beside the walk that validates the same
/// graph; a test holds the list against the options types' <c>[Secret]</c> marks, so a secret added to the model and
/// not here fails there.
/// </summary>
internal static class FathomSecretWords
{
    /// <summary>The words, those not said left out.</summary>
    /// <param name="options">The configuration.</param>
    public static IEnumerable<(string Key, string Word)> In(FathomConfiguration options)
        => All(options).Where(static said => said.Word is not null).Select(static said => (said.Key, said.Word!));

    private static IEnumerable<(string Key, string? Word)> All(FathomConfiguration options)
    {
        foreach ((string name, FathomPolicyOptions policy) in options.Policies)
            yield return ($"Fathom:Policies:{name}:Set:Community", policy.Set?.Community);

        foreach ((string name, FathomEnvironmentOptions environment) in options.Environments)
            foreach ((string, string?) said in Level($"Fathom:Environments:{name}", environment)) yield return said;

        for (int i = 0; i < (options.Security?.Users.Count ?? 0); i++)
        {
            SnmpUserOptions user = options.Security!.Users[i];
            string here = $"Fathom:Security:Users:{i}";
            yield return ($"{here}:AuthPassword", user.AuthPassword);
            yield return ($"{here}:AuthKey", user.AuthKey);
            yield return ($"{here}:PrivPassword", user.PrivPassword);
            yield return ($"{here}:PrivKey", user.PrivKey);
        }

        // A sink's settings are its kind's own words, a secret only where one says it is.
        foreach ((string name, FathomSinkOptions sink) in options.Sinks)
            foreach ((string setting, string value) in sink.Settings)
                if (FathomSecretReference.Is(value) || FathomSecretProtector.IsProtected(value)) yield return ($"Fathom:Sinks:{name}:Settings:{setting}", value);

        foreach ((string name, SnmpAgentOptions agent) in options.Agents)
        {
            string here = $"Fathom:Agents:{name}";
            yield return ($"{here}:Community", agent.Community);
            yield return ($"{here}:WriteCommunity", agent.WriteCommunity);
            foreach ((string network, string community) in agent.Communities) yield return ($"{here}:Communities:{network}", community);
            foreach ((string network, string community) in agent.WriteCommunities) yield return ($"{here}:WriteCommunities:{network}", community);
        }
    }

    private static IEnumerable<(string Key, string? Word)> Level(string here, IFathomScopeWords level)
    {
        yield return ($"{here}:Community", level.Community);
        yield return ($"{here}:Discover:Community", level.Discover?.Community);
        foreach ((string name, SnmpTargetOptions target) in level.Targets) yield return ($"{here}:Targets:{name}:Community", target.Community);
        foreach ((string name, FathomScopeOptions scope) in level.Scopes)
            foreach ((string, string?) said in Level($"{here}:Scopes:{name}", scope)) yield return said;
    }
}
