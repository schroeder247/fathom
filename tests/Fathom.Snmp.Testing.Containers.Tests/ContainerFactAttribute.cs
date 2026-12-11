// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Xunit;

namespace Fathom.Testing.Containers.Tests;

/// <summary>
/// <b>A fact that starts a container.</b> The lab tier (CONTRIBUTING.md, "Where a test belongs"): skipped unless
/// <c>FATHOM_LAB=1</c>, which the Lab workflow sets on a runner with a container engine, so the gate on every push
/// and every OS passes without one and says why these did not run.
/// </summary>
public sealed class ContainerFactAttribute : FactAttribute
{
    public ContainerFactAttribute([System.Runtime.CompilerServices.CallerFilePath] string? sourceFilePath = null, [System.Runtime.CompilerServices.CallerLineNumber] int sourceLineNumber = -1)
        : base(sourceFilePath, sourceLineNumber)
    {
        if (Environment.GetEnvironmentVariable("FATHOM_LAB") != "1")
            Skip = "starts a container: the lab tier, FATHOM_LAB=1 where Testcontainers reaches an engine (the Lab workflow)";
    }
}
