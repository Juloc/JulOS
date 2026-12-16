#!/bin/sh
# Checks the start package without starting anything: the syntax of get.sh and of this file, then the compose files get.sh writes
# (into a throwaway folder, with made-up secrets) must pass `docker compose config`. Ends with "check: green" or the first failure.
set -eu
HERE=$(cd "$(dirname "$0")" && pwd)
TMP=$(mktemp -d "${TMPDIR:-/tmp}/start-check.XXXXXX")
trap 'rm -rf "$TMP"' EXIT INT TERM

sh -n "$HERE/get.sh"
sh -n "$HERE/check.sh"

for variant in "" "--catalog https://catalog.example.com/catalog.json"; do
  rm -rf "$TMP/out"
  # shellcheck disable=SC2086
  sh "$HERE/get.sh" --dir "$TMP/out" --write-only $variant >/dev/null
  for project in db julos docker-app caddy; do
    docker compose -f "$TMP/out/$project/docker-compose.yml" config -q
    [ "$(stat -c %a "$TMP/out/$project/.env")" = 600 ] || { echo "check: $project/.env is not mode 600" >&2; exit 1; }
  done
done

# only caddy publishes ports; the socket is only in the docker app
if grep -l "^    ports:" "$TMP/out"/*/docker-compose.yml | grep -v "/caddy/" >/dev/null; then echo "check: a project other than caddy publishes a port" >&2; exit 1; fi
if grep -l "docker.sock" "$TMP/out"/*/docker-compose.yml | grep -v "/docker-app/" >/dev/null; then echo "check: the docker socket is in another project" >&2; exit 1; fi
echo "check: green"
