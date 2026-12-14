// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Fathom;

/// <summary>
/// <b>The MIB is an ambient service.</b> Registered once and resolved by everything that names an object, so
/// no builder is ever handed a provider and no call site says <c>WithMib(mib)</c>.
/// </summary>
/// <remarks>
/// <para>
/// Every verb here <b>writes the one options graph</b>, which is what makes the fluent face and the file face
/// the same face: <c>AddMibDirectory(path)</c> and <c>Fathom:Mibs:Directories</c> land in the same list and
/// are composed by the same root. An earlier draft registered its own services instead and the
/// <c>FA1001</c> analyzer refused to compile it — correctly, because a directory path is exactly the kind of
/// thing a file should have been able to say.
/// </para>
/// <para>
/// The corpus is built lazily, on first resolution, so composing a container stays cheap and a missing
/// directory fails where the MIB is first asked for rather than inside someone's startup chain — by
/// <see cref="SnmpMibSource"/>, which also follows the directories the graph names.
/// </para>
/// </remarks>
public static class FathomMibServiceCollectionExtensions
{
    /// <summary>Register the MIB provider, optionally shaped.</summary>
    /// <param name="services">The collection.</param>
    /// <param name="configure">
    /// What to add to the corpus, e.g. <c>mib =&gt; mib.With(AcmeFanMib.Module)</c>, a module the build compiled. Composes with every other
    /// MIB verb, in registration order. A delegate, because a MIB is immutable and composing one returns a
    /// new one — and because what code hands over here a configuration could never carry.
    /// </param>
    public static IServiceCollection AddSnmpMib(
        this IServiceCollection services, Func<SnmpMib, SnmpMib>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSnmpOptionsGraph();
        // The source folds the corpus and follows its directories; the corpus itself resolves to whatever the
        // source holds now -- an immutable value, so a holder keeps the one it took.
        services.TryAddSingleton<SnmpMibSource>();
        services.TryAddTransient(provider => provider.GetRequiredService<SnmpMibSource>().Current);
        // The modules known as types: what a surface without generics asks for a name's compiled shape.
        // The configuration's compiled MIB assemblies are loaded once per container, and unloaded with it.
        // They follow the section as the corpus does: composed again when it or its MIB text changes, the old set
        // unloaded. The source owns every set it composed; a resolved MibTypes is whatever is current at that moment.
        services.TryAddSingleton(provider => new MibTypesSource(
            provider.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<FathomConfiguration>>(),
            provider.GetRequiredService<SnmpMibSource>(),
            provider.GetService<IMibAssemblyCompiler>(),
            provider.GetService<Microsoft.Extensions.Logging.ILoggerFactory>()));
        services.TryAddTransient(provider => provider.GetRequiredService<MibTypesSource>().Current);

        if (configure is not null)
            services.Configure<FathomConfiguration>(options => Mibs(options).Configure.Add(configure));

        return services;
    }

    /// <summary>Import every MIB module in a directory — how vendor MIBs are actually shipped.</summary>
    /// <param name="services">The collection.</param>
    /// <param name="directory">Where the modules are.</param>
    public static IServiceCollection AddMibDirectory(this IServiceCollection services, string directory)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(directory);

        services.Configure<FathomConfiguration>(options => Mibs(options).Directories.Add(directory));
        return services.AddSnmpMib();
    }

    /// <summary>Import one MIB module file.</summary>
    /// <param name="services">The collection.</param>
    /// <param name="path">The <c>.mib</c> file.</param>
    public static IServiceCollection AddMibModuleFile(this IServiceCollection services, string path)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(path);

        services.Configure<FathomConfiguration>(options => Mibs(options).Modules.Add(path));
        return services.AddSnmpMib();
    }

    /// <summary>Import one MIB module from its text.</summary>
    /// <param name="services">The collection.</param>
    /// <param name="name">What to call it if the text does not name itself.</param>
    /// <param name="text">The module, as an SMI file's contents.</param>
    public static IServiceCollection AddMibModule(this IServiceCollection services, string name, string text)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(text);

        services.Configure<FathomConfiguration>(options => Mibs(options).Inline.Add(new SnmpInlineModule(name, text)));
        return services.AddSnmpMib();
    }

    /// <summary>
    /// The <c>mibs:</c> section, created if this is the first verb to write it. A section is absent until
    /// something declares it — the generated property is nullable for exactly that reason — so a verb that
    /// writes one takes responsibility for its existence.
    /// </summary>
    private static SnmpMibOptions Mibs(FathomConfiguration options) => options.Mibs ??= new SnmpMibOptions();
}
