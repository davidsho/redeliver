#!/usr/bin/env bash
# Builds, lints and tests everything. Exits 0 only if all of it passes.
# Needs .NET 10, Node 22 and Docker. NATS_VERSION picks the NATS server the tests use, 2.15 if not set.
set -euo pipefail
cd "$(dirname "$0")"

echo "==> UI: install"
npm ci --prefix ui --no-audit --no-fund

echo "==> UI: lint, test and build"
npm run lint --prefix ui & lint=$!
npm test --prefix ui -- --watch=false & test=$!
npm run build --prefix ui & build=$!
wait "$lint"
wait "$test"
wait "$build"

# After the UI build, because the server serves its output.
echo "==> Server: build and lint"
dotnet build Redeliver.slnx
dotnet format Redeliver.slnx --verify-no-changes --no-restore

echo "==> Server: test against NATS ${NATS_VERSION:-2.15}"
dotnet test --solution Redeliver.slnx --no-build

echo "==> Everything passed"
