// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using System.CommandLine;
using System.Net;
using Fathom.Snmp;

namespace Fathom.Cli;

/// <summary>The commands that build a config: <c>config init</c> starts one, <c>config add</c> puts devices in it.</summary>
internal sealed partial class CliApp
{
    /// <summary><c>config init</c>: a config with one environment and nothing in it yet, never over a file that is there.</summary>
    internal async Task<int> ConfigInitAsync(ParseResult parse, CancellationToken cancellationToken)
    {
        string path = parse.GetResult(_syntax.Config) is { Implicit: false } && parse.GetValue(_syntax.Config) is { } named ? named
            : _environment(CliReach.ConfigurationVariable) is { Length: > 0 } exported ? exported
            : Path.Combine(_userConfiguration, "fathom.yaml");
        if (Path.GetExtension(path).ToUpperInvariant() is not (".YAML" or ".YML")) throw new ArgumentException($"'{path}': config init writes YAML; name a .yaml file");
        if (File.Exists(path)) return await FailedAsync(CliExit.Failed, $"'{path}' is already there; fathom config add puts devices in it").ConfigureAwait(false);
        string environment = parse.GetRequiredValue(_syntax.FirstEnvironment);

        // The community given here is the config's own word, to be written. One from the environment is not: it is kept there to
        // be kept out of files.
        string started = $$"""
            # A Fathom config. fathom config add puts devices in it; every key is described at
            # https://schroeder247.github.io/fathom/articles/reference/config-file.html
            Fathom:
              Environments:

            """;
        string text = FathomConfigText.AddEnvironment(started, environment, parse.GetValue(_syntax.Community) ?? "public");
        cancellationToken.ThrowIfCancellationRequested();
        if (Path.GetDirectoryName(Path.GetFullPath(path)) is { } folder) Directory.CreateDirectory(folder);
        FathomConfigFile.Write(path, text, secret: true);
        await _out.WriteLineAsync($"{path}: started, with the environment '{environment}'").ConfigureAwait(false);
        return CliExit.Done;
    }

    /// <summary>The file <paramref name="command"/> puts a line in. One that is not there is said to be missing, before what a file has to be is.</summary>
    private static string Editable(string path, string command)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) throw new FileNotFoundException($"the config '{path}' does not exist; fathom config init starts one", path);
        return !Directory.Exists(path) && Path.GetExtension(path).ToUpperInvariant() is ".YAML" or ".YML" or ".JSON" ? path
            : throw new ArgumentException($"'{path}': {command} puts a line in a YAML or a JSON file");
    }

    /// <summary>
    /// <c>config add</c>: each address is asked its name, as the scope it goes in would ask it, and the ones that answer
    /// are put in the file, a line each. A network's silent addresses are nobody's; an address given by itself that does
    /// not answer is said, and left out.
    /// </summary>
    internal Task<int> ConfigAddAsync(ParseResult parse, CancellationToken cancellationToken) => WithReachAsync(parse, async reach =>
    {
        string path = Editable(reach.Configuration!, "config add");
        string scope = parse.GetValue(_syntax.Into) is { } into ? into.Trim('/')
            : reach.Fathom.Options.Environments.Count == 1 ? reach.Fathom.Options.Environments.Keys.Single()
            : throw new ArgumentException($"the config has {reach.Fathom.Options.Environments.Count} environments; say which with --to ({string.Join(", ", reach.Fathom.Options.Environments.Keys)})");

        string[] given = parse.GetRequiredValue(_syntax.Added);
        var words = given.Select(word => (Word: word, Addresses: SnmpSweep.Addresses(word, out bool network), Network: network)).ToArray();
        string? called = parse.GetValue(_syntax.AddedName);
        bool unasked = parse.GetValue(_syntax.Unasked);
        if (called is not null && (words.Length > 1 || words[0].Network)) throw new ArgumentException("--name names one device; give one address with it");
        if (called?.IndexOfAny([':', '/']) >= 0) throw new ArgumentException($"--name: '{called}' cannot be a name; ':' and '/' are how a config writes a path");
        if (unasked && words.FirstOrDefault(word => word.Network).Word is { } asked) throw new ArgumentException($"--no-probe: '{asked}' is a network, and only asking says which of its addresses are devices");
        if (parse.GetValue(_syntax.User) is { } user && !reach.Declares(user)) throw new ArgumentException($"--user: the config's Security section declares no user '{user}', so a target cannot name it");

        // How the scope would reach a device, and which devices the config already has.
        SnmpTarget settled = await reach.IntoAsync(scope, cancellationToken).ConfigureAwait(false);
        var there = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (IFathomTargetNode node in reach.Fathom.Environments.Targets) there.TryAdd(Place(node.Target.EndPoint), node.Name);
        string environment = scope.Split('/')[0];
        HashSet<string> taken = new(reach.Fathom.Environments.TryGetValue(environment, out FathomEnvironment? tree) ? tree.Targets.Select(node => node.Name) : [], StringComparer.OrdinalIgnoreCase);

        List<(string Address, bool Network)> asking = [.. words.SelectMany(word => word.Addresses.Select(address => (address, word.Network))).DistinctBy(one => one.address, StringComparer.OrdinalIgnoreCase)];
        var rows = new List<CliRecord>();
        foreach ((string address, _) in asking.Where(one => there.ContainsKey(Place(SnmpAddress.Parse(one.Address)))).ToArray())
            rows.Add(new CliRecord(null, there[Place(SnmpAddress.Parse(address))], address, null, "already there"));
        asking.RemoveAll(one => there.ContainsKey(Place(SnmpAddress.Parse(one.Address))));

        // A network is mostly empty, so its addresses are not waited for as a device is; what the command line says stands.
        IReadOnlyList<SnmpFoundDevice> found = unasked
            ? [.. asking.Select(one => new SnmpFoundDevice(one.Address, one.Address, null, null, null))]
            : await SnmpSweep.SweepAsync(
                [.. asking.Select(one => settled with
                {
                    Name = one.Address,
                    EndPoint = SnmpAddress.Parse(one.Address),
                    Timeout = one.Network ? parse.GetValue(_syntax.Timeout) ?? SnmpSweep.DefaultTimeout : settled.Timeout,
                    Retries = one.Network ? parse.GetValue(_syntax.Retries) ?? 1 : settled.Retries,
                })],
                reach.Fathom.Channels, taken, cancellationToken).ConfigureAwait(false);
        if (called is not null && found.Count == 1) found = [found[0] with { Name = called }];

        var silent = asking.Where(one => !one.Network && !found.Any(device => device.Address == one.Address)).Select(one => one.Address).ToList();
        foreach (string address in silent)
            await _error.WriteLineAsync($"fathom: '{address}' did not answer, so it is not added; check the address and the community, or add it all the same with --no-probe").ConfigureAwait(false);

        // Only what the command line said and the scope does not is the target's own word.
        List<KeyValuePair<string, string>> own = [];
        string? community = parse.GetValue(_syntax.Community);
        if (community is not null) own.Add(new("Community", community));
        if (parse.GetValue(_syntax.SnmpVersion) is { } version) own.Add(new("Version", version.ToString()));
        if (parse.GetValue(_syntax.User) is { } declared) own.Add(new("User", declared));
        bool dry = parse.GetValue(_syntax.AddedWhatIf);
        if (found.Count > 0)
        {
            string text = FathomConfigText.AddTargets(await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false), scope,
                [.. found.Select(device => new KeyValuePair<string, IReadOnlyList<KeyValuePair<string, string>>>(device.Name, [new("Address", device.Address), .. own]))]);
            // As the config would then stand: what a start would refuse is refused here, and the file is as it was.
            string at = $"Environments:{string.Join(":Scopes:", scope.Split('/'))}:Targets";
            reach.Fathom.Set(found.SelectMany(device => own.Prepend(new("Address", device.Address)).Select(word => new KeyValuePair<string, object?>($"{at}:{device.Name}:{word.Key}", word.Value))).ToDictionary());
            if (!dry)
            {
                bool plaintextCommunity = community is not null
                    && !FathomSecretReference.Is(community)
                    && !FathomSecretProtector.IsProtected(community);
                if (plaintextCommunity && !OperatingSystem.IsWindows()
                    && (File.GetUnixFileMode(path) & (UnixFileMode.GroupRead | UnixFileMode.OtherRead)) != 0)
                    await NoteAsync(parse, $"{path}: adding a plaintext community restricts this readable config to its owner (mode 0600)").ConfigureAwait(false);
                FathomConfigFile.Write(path, text, secret: plaintextCommunity);
            }
        }

        rows.AddRange(found.Select(device => new CliRecord(null, device.Name, device.Address, device.SysName, dry ? "would be added" : "added")));
        CliOutputFormat format = Format(parse);
        if (rows.Count > 0 || format is not CliOutputFormat.Text)
        {
            await using CliRecordWriter output = CliRecordWriter.Create(format is CliOutputFormat.Text ? CliOutputFormat.Table : format, _out, ["target", "address", "sys_name", "result"]);
            foreach (CliRecord row in rows) await output.WriteAsync(row).ConfigureAwait(false);
        }

        await NoteAsync(parse, $"{path}: {found.Count} device(s) {(dry ? "would be " : string.Empty)}added to {scope}").ConfigureAwait(false);

        return rows.Count == 0 ? CliExit.NoAnswer : silent.Count > 0 ? CliExit.Partial : CliExit.Done;
    }, cancellationToken, settling: true);

    // Where a device is, as one text however it was written.
    private static string Place(EndPoint at) => at is DnsEndPoint host ? $"{host.Host}:{host.Port}" : at.ToString()!;
}
