#!/usr/bin/env bash
# CI ONLY: separate binary and loopback database. Source this script from a job with PostgreSQL.
set -euo pipefail
export ASPNETCORE_ENVIRONMENT=Qualification
export CAFE_QUALIFICATION_ACK=synthetic-only
export ConnectionStrings__Cafe='Host=127.0.0.1;Database=cafe_qualification;Username=cafe;Password=synthetic_ci_only'
export CAFE_BOOTSTRAP_USERNAME=ci-owner
export CAFE_BOOTSTRAP_PASSWORD='Synthetic-CI-owner-2026!'
export CAFE_BOOTSTRAP_DISPLAY_NAME='CI Owner'
export CAFE_BOOTSTRAP_BRANCH='CI Branch'
export CAFE_QUALIFICATION_TERMINAL='f11806e5-fd44-4bfc-9351-000000000001'
export ASPNETCORE_Kestrel__Certificates__Default__Path="$RUNNER_TEMP/cafe-qualification.pfx"
export ASPNETCORE_Kestrel__Certificates__Default__Password='synthetic-cert-only'
export CAFE_BROWSER_BASE_URL='https://localhost:5443'
export CAFE_TEST_OWNER_USERNAME="$CAFE_BOOTSTRAP_USERNAME"
export CAFE_TEST_OWNER_PASSWORD="$CAFE_BOOTSTRAP_PASSWORD"
export CAFE_REQUIRE_IAM=1
mkdir -p "$RUNNER_TEMP/cafe-qualification"
cart=false
if [[ "${CAFE_QUALIFICATION_BUSINESS:-false}" == true ]] && grep -q 'public sealed record ConfirmCart(' src/Cafe.Api/Modules/Sales/Persistence/SalesTransactions.cs 2>/dev/null; then cart=true; fi
finance_custody=false
if [[ "${CAFE_QUALIFICATION_BUSINESS:-false}" == true ]] && grep -q 'public sealed record MixedRefund(' src/Cafe.Api/Modules/Sales/Persistence/SalesTransactions.cs 2>/dev/null; then finance_custody=true; fi
recovery=false
if [[ "${CAFE_QUALIFICATION_BUSINESS:-false}" == true ]] && grep -q 'public sealed record ReviewPhysicalRecovery(' src/Cafe.Api/Modules/Sales/Persistence/SalesTransactions.cs 2>/dev/null; then recovery=true; fi
dotnet build src/Cafe.Api/Cafe.Api.csproj -c Release -p:CafeQualificationHost=true -p:CafeQualificationBusiness="${CAFE_QUALIFICATION_BUSINESS:-false}" -p:CafeQualificationCart="$cart" -p:CafeQualificationFinanceCustody="$finance_custody" -p:CafeQualificationRecovery="$recovery" -p:NuGetAudit=true -p:NuGetAuditMode=all -o "$RUNNER_TEMP/cafe-qualification"
dll="$RUNNER_TEMP/cafe-qualification/Cafe.Api.dll"
dotnet "$dll" --migrate
dotnet "$dll" --bootstrap-owner
dotnet dev-certs https -ep "$ASPNETCORE_Kestrel__Certificates__Default__Path" -p "$ASPNETCORE_Kestrel__Certificates__Default__Password"
dotnet "$dll" > "$RUNNER_TEMP/cafe-qualification-host.log" 2>&1 &
export CAFE_QUALIFICATION_PID=$!
if [[ "${CAFE_QUALIFICATION_EXTERNAL_CLEANUP:-0}" != 1 ]]; then trap 'kill "$CAFE_QUALIFICATION_PID" 2>/dev/null || true' EXIT; fi
curl -k --retry 20 --retry-connrefused --retry-delay 1 --fail "$CAFE_BROWSER_BASE_URL/health/ready"
kill -0 "$CAFE_QUALIFICATION_PID"
