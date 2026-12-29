#!/usr/bin/env bash
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
# Run from the repository root after a Release build. Run the regression subset on both frameworks.
set -eu
project=tests/Fathom.Snmp.AgentX.Tests
out=$(mktemp -d)
echo "Review outputs in $out"
failed=0
for framework in net10.0 net11.0; do
    dotnet "$project/bin/Release/$framework/Fathom.Snmp.AgentX.Tests.dll" --filter-class '*StandardsReviewTests' \
        --minimum-expected-tests 35 --report-trx --results-directory "$out/trx/$framework" || failed=1
done
exit "$failed"
