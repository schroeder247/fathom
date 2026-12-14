# syntax=docker/dockerfile:1
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. If a copy of the MPL was not distributed with this
# file, You can obtain one at https://mozilla.org/MPL/2.0/.
# SPDX-FileCopyrightText: 2026 Fathom contributors
# SPDX-License-Identifier: MPL-2.0
#
# The fathom command line as a container image: the release's own self-contained Linux program, for the platform being
# built, in /usr/lib/fathom-snmp as the Linux packages install it, on Microsoft's runtime-deps image -- what a self-contained
# .NET app needs (glibc, OpenSSL, CA certificates) and nothing else. Chiseled: no shell, no package manager, and a
# non-root user. Built by tools/package-container.ps1 from a release folder, so the image runs the very program the
# release ships.
FROM mcr.microsoft.com/dotnet/runtime-deps:10.0-noble-chiseled
ARG TARGETARCH
COPY cli/${TARGETARCH}/program/ /usr/lib/fathom-snmp/
COPY cli/${TARGETARCH}/doc/ /usr/share/doc/fathom-snmp/
ENTRYPOINT ["/usr/lib/fathom-snmp/fathom"]
CMD ["--help"]
