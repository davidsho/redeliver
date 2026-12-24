#!/usr/bin/env bash
# This folder holds everything in the release that only this project needs. To reuse the rest elsewhere, replace it.
#
#   check-image.sh                      Builds the image from source, as compose.yaml says, and checks it.
#   check-image.sh <image> <version>    Checks a local image, and that it says it is that version.
#
# Starts Redeliver next to NATS and PostgreSQL, and passes if it connects to both. Needs port 8080.
set -euo pipefail
cd "$(dirname "$0")/../../.."
image=${1:-}
version=${2:-}

override='services: {}'
start=(--build)
if [ -n "$image" ]; then
  override="services: { redeliver: { image: '$image' } }"
  start=(--no-build)
fi
# A project of its own, so that cleaning up can't remove the data of someone trying Redeliver on this machine.
compose() { docker compose --project-name release-check --file compose.yaml --file - "$@" <<< "$override"; }

finish() {
  local result=$?
  if [ "$result" -ne 0 ]; then compose logs; fi
  compose down --volumes
  exit "$result"
}
trap finish EXIT

compose up --detach "${start[@]}"

# The app starts before the servers are ready, so this keeps trying.
connected=false
for _ in {1..30}; do
  # Includes curl's own error, so that a failure says what the last try did.
  if answer=$(curl -sS --fail --max-time 5 http://localhost:8080/api/connection 2>&1) \
    && jq -e '.nats.state == "connected" and .database.state == "connected"' <<< "$answer" > /dev/null; then
    connected=true
    break
  fi
  sleep 2
done
echo "$answer"
if [ "$connected" = false ]; then
  echo "::error::Not connected to both NATS and PostgreSQL"
  exit 1
fi

if [ -n "$version" ]; then
  log=$(compose logs redeliver)
  if ! grep -F "Redeliver $version is starting" <<< "$log"; then
    echo "::error::The image doesn't say it is version $version"
    exit 1
  fi
fi
