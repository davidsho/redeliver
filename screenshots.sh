#!/usr/bin/env bash
# Takes the README's screenshots again and saves them in docs/images. Needs what ./verify.sh needs.
set -euo pipefail
cd "$(dirname "$0")"

npm ci --prefix ui --no-audit --no-fund
npm run build --prefix ui
SCREENSHOTS_FOLDER="$PWD/docs/images" \
  dotnet test --project tests/Redeliver.Tests.Integration --filter-class '*.ReadmeScreenshotTests'
