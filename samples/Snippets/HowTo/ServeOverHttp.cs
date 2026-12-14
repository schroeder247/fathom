// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// SPDX-FileCopyrightText: 2026 Fathom contributors
// SPDX-License-Identifier: MPL-2.0
using Fathom;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Snippets.HowTo;

// docfx/articles/how-to/serve-over-http.md: MapFathom in an ASP.NET Core host, behind its authorization.
internal static class ServeOverHttp
{
    public static void Authorize(string[] args)
    {
        #region serve-over-http-authorize
        WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
        builder.Services.AddAuthentication(BearerTokenDefaults.AuthenticationScheme).AddBearerToken();
        builder.Services.AddAuthorization(policies => policies.AddPolicy("snmp-operators", p => p.RequireRole("netops")));
        builder.Services.AddFathom();                       // the host's Fathom section; Api: { AuthorizationPolicy: snmp-operators }

        WebApplication app = builder.Build();
        app.MapFathom();
        app.Run();
        #endregion
    }

    [ConfigurationExample("serve-over-http-api")]
    public static FathomConfiguration Api()
    {
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        #region serve-over-http-api
        builder.Services.AddFathom(fathom => fathom.WithApi(api =>
        {
            api.Path = "/snmp";
            api.AuthorizationPolicy = "snmp-operators";
        }));
        #endregion
        return Configured(builder.Services);
    }

    [ConfigurationExample("serve-over-http-anonymous")]
    public static FathomConfiguration Anonymous()
    {
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        #region serve-over-http-anonymous
        builder.Services.AddFathom(fathom => fathom.WithApi(api => api.AllowAnonymous = true));
        #endregion
        return Configured(builder.Services);
    }

    [ConfigurationExample("serve-over-http-writable")]
    public static FathomConfiguration Writable()
    {
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        #region serve-over-http-writable
        builder.Configuration["Fathom:Api:Writable"] = "true";
        builder.AddFathom();                                // the host's Fathom section, written through the context over the host
        #endregion
        return Configured(builder.Services);
    }

    public static void AuthorizeEverything(WebApplication app)
    {
        #region serve-over-http-require-authorization
        app.MapFathom().RequireAuthorization("snmp-readers");   // every route; the operating ones still need theirs too
        #endregion
    }

    // The configuration the container holds once the line above has run: what the host resolves at start.
    private static FathomConfiguration Configured(IServiceCollection services)
    {
        using ServiceProvider provider = services.BuildServiceProvider();
        return provider.GetRequiredService<IOptions<FathomConfiguration>>().Value;
    }
}
