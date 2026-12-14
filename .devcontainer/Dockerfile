# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. If a copy of the MPL was not distributed with this
# file, You can obtain one at https://mozilla.org/MPL/2.0/.
# SPDX-FileCopyrightText: 2026 Fathom contributors
# SPDX-License-Identifier: MPL-2.0
#
# The contributor's container, and the one CI runs the lab facts in: Microsoft's .NET dev-container image for the
# latest STS (PowerShell, git, a non-root `vscode` user), with the .NET it carries brought to the current servicing
# release from Microsoft's own images, which are rebuilt the day a release ships where the dev-container image lags:
# the STS's SDK, which builds both release lines the libraries target, and the LTS's shared runtimes beside it, so the
# net10.0 test runs are on .NET 10 rather than rolled forward. Then net-snmp's command-line tools, which the trap facts
# send with and which are the quickest way to poke an agent by hand. global.json pins the SDK's floor.
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS sts
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS lts
FROM mcr.microsoft.com/devcontainers/dotnet:11.0
COPY --from=sts /usr/share/dotnet/ /usr/share/dotnet/
COPY --from=lts /usr/share/dotnet/shared/ /usr/share/dotnet/shared/
RUN apt-get update \
 && apt-get install -y --no-install-recommends snmp jq \
 && rm -rf /var/lib/apt/lists/*
