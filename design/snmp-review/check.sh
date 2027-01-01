#!/usr/bin/env bash
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
# Run from the repository root after a Release build. Run the regression subset on both frameworks.
set -eu
out=$(mktemp -d)
echo "Review outputs in $out"
failed=0
run_project() {
    local framework=$1 project=Fathom.Snmp.$2.Tests minimum=$3
    dotnet "tests/$project/bin/Release/$framework/$project.dll" --filter-trait "Regression=Standards" \
        --minimum-expected-tests "$minimum" --report-trx --results-directory "$out/trx/$framework/$project" || failed=1
}
for framework in net10.0 net11.0; do
    run_project "$framework" Asn 7
    run_project "$framework" Wire 5
    run_project "$framework" Core 31
    run_project "$framework" AgentX 9
done
exit "$failed"
