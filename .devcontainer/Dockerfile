# The contributor's container, and the one CI runs the lab facts in: Microsoft's .NET dev-container image (the
# .NET 10 SDK, PowerShell 7.6, git, a non-root `vscode` user) plus net-snmp's command-line tools, which the trap
# facts send with and which are the quickest way to poke an agent by hand. global.json still pins the SDK band.
FROM mcr.microsoft.com/devcontainers/dotnet:10.0
RUN apt-get update \
 && apt-get install -y --no-install-recommends snmp jq \
 && rm -rf /var/lib/apt/lists/*
