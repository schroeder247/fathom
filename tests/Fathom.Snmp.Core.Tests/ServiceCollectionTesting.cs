// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.DependencyInjection;

namespace Fathom.Tests;

/// <summary>
/// The one way a test builds a container: with the container's own validation switched on, so a captive
/// dependency or an unconstructible registration fails the test that composed it rather than the first
/// request that resolves it (general IX.7, XII.4 — the host enables these only in Development since .NET 9).
/// </summary>
internal static class ServiceCollectionTesting
{
    public static ServiceProvider BuildValidated(this IServiceCollection services)
        => services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
}
