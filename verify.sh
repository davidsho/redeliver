#!/usr/bin/env bash
# Builds, lints and tests everything. Exits 0 only if all of it passes.
# Needs .NET 10, Node 22 and Docker. NATS_VERSION and POSTGRES_VERSION pick the servers the tests use, 2.15 and 19 if
# not set.
set -euo pipefail
cd "$(dirname "$0")"

echo "==> Release rules: test"
node --test .github/release/*.test.mjs

echo "==> UI: install"
npm ci --prefix ui --no-audit --no-fund

echo "==> UI: lint, test and build, while the server's packages are restored"
npm run lint --prefix ui & lint=$!
npm test --prefix ui -- --watch=false & test=$!
npm run build --prefix ui & build=$!
dotnet restore Redeliver.slnx & restore=$!
# Waits for all four before failing, so that none is left running.
failed=0
for job in "$lint" "$test" "$build" "$restore"; do wait "$job" || failed=1; done
[ "$failed" -eq 0 ]

# After the UI build, because the server serves its output.
echo "==> Server: build and lint"
dotnet build Redeliver.slnx --no-restore
dotnet format Redeliver.slnx --verify-no-changes --no-restore

echo "==> Server: test against NATS ${NATS_VERSION:-2.15} and PostgreSQL ${POSTGRES_VERSION:-19}"
dotnet test --solution Redeliver.slnx --no-build

echo "==> Everything passed"
