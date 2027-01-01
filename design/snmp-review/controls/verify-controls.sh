#!/usr/bin/env bash
# This Source Code Form is subject to the terms of the Mozilla Public
# License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
# Fathom 3a66ad5. Run from a Release checkout with the Linux CI prerequisites.
# Use an isolated, unprivileged Podman container with no external network.
# Supply an empty output directory. Tests and coverage use disposable build files.
set -euo pipefail
if [ ! -f Fathom.slnx ]; then echo "Run from the repository root" >&2; exit 2; fi
out=${1:?provide an empty directory for run artifacts}
mkdir -p "$out"
out=$(cd "$out" && pwd)
if [ -n "$(ls -A "$out")" ]; then echo "Use an empty output directory"; exit 2; fi
failed=0
check() {
    local framework=$1 project=$2 namespace=$3 kind=$4
    shift 4
    local assembly="Fathom.Snmp.$project.Tests"
    local exe="tests/$assembly/bin/Release/$framework/$assembly.dll"
    local log="$out/$project-$framework-$kind"
    local filters=()
    for selector in "$@"; do filters+=("--filter-$kind" "$namespace.$selector"); done
    mkdir "$log"
    if timeout 360 dotnet "$exe" "${filters[@]}" --minimum-expected-tests "$#" \
        --results-directory "$log" --report-trx --coverage --coverage-output-format cobertura \
        >"$log/output.log" 2>&1; then
        echo "PASS $project $framework $kind $(grep "succeeded:" "$log/output.log" | tail -1)"
    else
        echo "FAILED $project $framework $kind. See $log/output.log" >&2
        failed=1
    fi
}
for tfm in net10.0 net11.0; do
    check "$tfm" Asn Fathom.Asn.Tests class BerInteropTests OidArcBoundTests OidRootPackingTests
    check "$tfm" Wire Fathom.Wire.Tests class SnmpEngineIdentityTests SnmpTargetTests UsmUserStoreTests UsmCryptoTests \
            Sha224Tests V3CodecTests
    check "$tfm" AgentX Fathom.AgentX.Tests class AgentXAgentResponderTests CompositionTests RegistryTests
    check "$tfm" AspNetCore Fathom.AspNetCore.Tests class ConfigurationSecretTests EndpointTests
    if [ "$tfm" = "net10.0" ]; then
        check "$tfm" Cli Fathom.Cli.Tests class SecretCommandTests ConfigCommandTests V3Tests
        check "$tfm" PowerShell Fathom.PowerShell.Tests class SecretCmdletTests SecretStoreCmdletTests ModuleDependencyTests
        check "$tfm" PowerShell Fathom.PowerShell.Tests method CmdletTests.Get_FathomConfig_names_each_keys_source_and_each_words_origin_and_withholds_secrets \
            CmdletTests.The_configs_views_withhold_its_secrets \
            CmdletTests.A_secret_in_a_log_record_is_erased_before_it_reaches_the_shell \
            BuilderTests.A_configuration_written_to_a_file_redacts_its_credentials_unless_asked \
            BuilderTests.A_configuration_with_agents_exports_redacted \
            BuilderTests.A_user_is_added_with_its_secrets_held_securely \
            BuilderTests.No_cmdlet_takes_a_secret_as_text \
            AdminFlowTests.Save_leaves_a_secret_laid_over_the_file_where_it_is
    fi
    check "$tfm" Core Fathom.Core.Tests class VacmAccessSelectionTests VacmAgentTests VacmNotifyViewTests VacmPrecedenceTests \
            LogRedactionTests FathomHostSecretTests SecretRegistrationTests SecretStoreTests \
            EncryptedSecretTests CompositionKeyTests UsmEngineTests UsmStepOrderTests \
            SnmpGraphUsmUserStoreTests V3FailurePathLogTests TlsTransportTests TlsTargetMapTests \
            TlsNotificationTests TlstmStatisticsTests SnmpMessageSizeTests ResponseBudgetTests \
            AgentSetTests FathomHostLifecycleTests FathomHostOverHostTests SnmpEngineTargetTests \
            EffectiveConfigurationTests
    check "$tfm" Core Fathom.Core.Tests method NotificationTests.A_v1_traps_community_is_carried_as_the_secret_and_never_as_a_varbind \
            LoggingTests.A_secret_cannot_be_formatted_into_a_log \
            ConfigurationTests.A_community_from_config_is_protected_immediately
    check "$tfm" Configuration Fathom.Configuration.Tests class YamlConfigurationTests FathomConfigFileTests FathomConfigTextTests
    check "$tfm" Configuration.Generator Fathom.Configuration.Generator.Tests class FathomOptionsGraphGeneratorTests CompositionVerbAnalyzerTests
    check "$tfm" Dtls Fathom.Dtls.Tests class DtlsNotificationTests DtlsTransportTests
    check "$tfm" Mib.Runtime Fathom.Mib.Runtime.Tests class MibCompiledHereTests MibAssemblyCompilerTests MibGeneratorDiagnosticsTests MibGeneratorTypingTests \
            MibReloadTests
    check "$tfm" Secrets.System Fathom.Secrets.Tests class SystemStoreTests
    check "$tfm" Secrets.Aws Fathom.Secrets.Tests class AwsSecretsManagerTests
    check "$tfm" Secrets.AzureKeyVault Fathom.Secrets.Tests class AzureKeyVaultTests
    check "$tfm" Secrets.HashiCorpVault Fathom.Secrets.Tests class HashiCorpVaultTests
    check "$tfm" Templates Fathom.Templates.Tests class ProjectionTests TriggerTranslationTests
    check "$tfm" Store Fathom.Store.Tests class StoreSectionTests StoreTests
    check "$tfm" Compute Fathom.Compute.Tests class MergeLawTests FathomMomentsTests FathomCorrelationTests
    check "$tfm" Analysis Fathom.Analysis.Tests class AnomalyTests
    check "$tfm" Integration Fathom.Integration.Tests class TwinAgentContractTests
done
echo "Check individual counts with python3 design/snmp-review/controls/verify-results.py \"$out\""
exit "$failed"
