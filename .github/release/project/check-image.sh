#!/usr/bin/env bash
# This folder holds everything in the release that only this project needs. To reuse the rest elsewhere, replace it.
#
#   check-image.sh                      Builds the image from source, as compose.yaml says, and checks it.
#   check-image.sh <image> <version>    Checks a local image, and that it says it is that version.
#
# Starts Redeliver next to NATS and PostgreSQL, and passes if it connects to both without logging a problem,
# and Docker shows its health correctly. Needs port 8080.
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
  # Without waiting for an app that this froze.
  compose down --volumes --timeout 1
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

container=$(compose ps --quiet redeliver)
# Prints the status that `docker ps` shows, and how many checks in a row have failed.
health() { docker inspect --format '{{.State.Health.Status}} {{.State.Health.FailingStreak}}' "$container"; }
fail_health() {
  docker inspect --format '{{json .State.Health}}' "$container"
  echo "::error::$1"
  exit 1
}

echo "==> Docker shows it as healthy"
for _ in {1..10}; do
  if [ "$(health)" = "healthy 0" ]; then break; fi
  sleep 1
done
if [ "$(health)" != "healthy 0" ]; then fail_health "Not healthy although it is connected"; fi

echo "==> The first start logged no problems"
# "error" also finds what .NET's own libraries print, which has no level.
log=$(compose logs --no-log-prefix redeliver)
if grep -iE '^(warn|fail|crit):|^ +at |error' <<< "$log"; then
  echo "::error::The first start logged the problems above"
  exit 1
fi

echo "==> It stays healthy without NATS and PostgreSQL"
compose stop nats postgres
# Long enough for another check, which Docker runs every 20 seconds.
sleep 25
if [ "$(health)" != "healthy 0" ]; then fail_health "Not healthy without NATS and PostgreSQL"; fi

# Only for an image built here. A release runs that too, and checking it twice would make the release slower.
if [ -z "$image" ]; then
  echo "==> It becomes unhealthy within 2 minutes when it stops answering"
  docker kill --signal STOP "$container"
  SECONDS=0
  while [[ $(health) != unhealthy* && $SECONDS -lt 120 ]]; do sleep 1; done
  echo "$(health) after $SECONDS seconds"
  if [[ $(health) != unhealthy* ]]; then fail_health "Still not unhealthy after 2 minutes"; fi
fi
