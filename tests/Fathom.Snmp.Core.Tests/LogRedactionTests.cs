// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using System.Reflection;
using Fathom.Snmp;
using Microsoft.Extensions.Compliance.Redaction;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Fathom.Core.Tests;

/// <summary>
/// <b>A classification only protects what it is attached to.</b> <c>AddFathom</c> registers an
/// <see cref="ErasingRedactor"/> for <c>FathomTaxonomy.Secret</c>, and <c>[Secret]</c> marks nineteen model
/// members. Between the two there is nothing: no log message hands a classified value to the pipeline, so the
/// redactor is registered against traffic that never arrives.
/// <para>
/// The proof is mechanical. The compliance logging generator emits 57 methods into <c>Fathom.Snmp.Core</c> and
/// <b>zero</b> redaction calls, because redaction is emitted per classified parameter and there are none.
/// Every log method that reports on a target takes it as a <see langword="string"/> the caller has already
/// flattened — and a string that arrives at the logger has lost the mark that would have redacted it.
/// </para>
/// <para>
/// So this is not a missing call to <c>EnableRedaction</c>. Enabling redaction on a surface that carries no
/// classification changes nothing; the gap is upstream of it. <c>Fathom.Snmp.Core.csproj:50</c> justifies the
/// <c>Microsoft.Extensions.Telemetry.Abstractions</c> reference as "[LogProperties]: a target logged as
/// structured state, redacted by classification", which is the right design and is not what the code does.
/// Defect id G16 (September 2026 review); the same attribute is unread by System.Text.Json, which
/// is <b>C1</b>.
/// </para>
/// </summary>
public sealed class LogRedactionTests
{
    /// <summary>
    /// <b>The guard.</b> The half that works: what <c>AddFathom</c> registers really does erase a secret when a
    /// secret reaches it. This is what localises the defect — the machinery is sound, so the only thing
    /// missing is a caller, and the fix is not "replace the redactor".
    /// </summary>
    [Fact]
    public async Task What_AddSnmp_registers_erases_a_value_the_taxonomy_classifies()
    {
        await using ServiceProvider services = new ServiceCollection().AddFathom().BuildServiceProvider();

        Redactor secret = services.GetRequiredService<IRedactorProvider>().GetRedactor(FathomTaxonomy.Secret);

        Assert.Equal(string.Empty, secret.Redact("s3cr3t-community"));
    }

    /// <summary>
    /// Every method the logging generators produced for Fathom: public static, taking an
    /// <see cref="ILogger"/> first. Reflection rather than a list, so a log method added tomorrow is covered
    /// without a second edit — the same reason <c>FathomSecrets</c> discovers its marks instead of listing them.
    /// </summary>
    private static IEnumerable<MethodInfo> LogMethods() =>
        from assembly in (Assembly[])[typeof(FathomLogging).Assembly, typeof(SnmpTarget).Assembly]
        from type in assembly.GetTypes()
        where type.IsAbstract && type.IsSealed                       // static class
        from method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
        let parameters = method.GetParameters()
        where parameters.Length > 0 && parameters[0].ParameterType == typeof(ILogger)
        select method;

    /// <summary>Does this parameter carry the mark into the logger — directly, or as structured state?</summary>
    private static bool CarriesClassification(ParameterInfo parameter) =>
        parameter.GetCustomAttributes(inherit: true).Any(a =>
            a is Microsoft.Extensions.Compliance.Classification.DataClassificationAttribute
            || a.GetType().FullName == "Microsoft.Extensions.Logging.LogPropertiesAttribute");

    /// <summary>
    /// <b>G16.</b> At least one log method must hand the pipeline something classified, or the redactor is
    /// unreachable by construction. The method this should be is the one that reports a target:
    /// <c>FathomLogging.Identified</c>, <c>PolicyMatched</c> and their neighbours take <c>string target</c>,
    /// and should take the <see cref="SnmpTarget"/> under <c>[LogProperties]</c> — which is both what the csproj
    /// says the package is for and the only shape in which <c>[Secret]</c> can do any work at a log site.
    /// <para>
    /// Stated as "at least one" rather than "these named five" on purpose: the fix is free to choose which
    /// call sites carry the object, and this holds the property that makes any of them meaningful.
    /// </para>
    /// </summary>
    [Fact]
    public void A_log_method_hands_the_pipeline_a_value_the_taxonomy_can_redact()
    {
        MethodInfo[] methods = [.. LogMethods()];
        Assert.NotEmpty(methods);       // the reflection found the surface, so an empty result below is real

        Assert.Contains(methods, m => m.GetParameters().Any(CarriesClassification));
    }
}
