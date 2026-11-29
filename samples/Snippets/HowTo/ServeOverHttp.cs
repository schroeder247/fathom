// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Fathom.Samples.Snippets.HowTo;

// docfx/articles/how-to/serve-over-http.md: MapFathom in an ASP.NET Core host, behind its authorization.
internal static class ServeOverHttp
{
    public static void Authorize(string[] args)
    {
        #region serve-over-http-authorize
        WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
        builder.Services.AddAuthentication(BearerTokenDefaults.AuthenticationScheme).AddBearerToken();
        builder.Services.AddAuthorization(policies => policies.AddPolicy("snmp-operators", p => p.RequireRole("netops")));
        builder.Services.AddSnmp();                       // the host's Fathom section; Api: { AuthorizationPolicy: snmp-operators }

        WebApplication app = builder.Build();
        app.MapFathom();
        app.Run();
        #endregion
    }

    public static void AuthorizeEverything(WebApplication app)
    {
        #region serve-over-http-require-authorization
        app.MapFathom().RequireAuthorization("snmp-readers");   // every route; the operating ones still need theirs too
        #endregion
    }
}
