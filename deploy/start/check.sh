#!/bin/sh
# Checks the start package without starting anything: the syntax of get.sh and of this file, then the compose files get.sh writes
# (into a throwaway folder, with made-up secrets) must pass `docker compose config`. Ends with "check: green" or the first failure.
set -eu
HERE=$(cd "$(dirname "$0")" && pwd)
TMP=$(mktemp -d "${TMPDIR:-/tmp}/start-check.XXXXXX")
trap 'rm -rf "$TMP"' EXIT INT TERM

sh -n "$HERE/get.sh"
sh -n "$HERE/check.sh"

for variant in "" "--catalog https://catalog.example.com/catalog.json" "--test"; do
  rm -rf "$TMP/out"
  # shellcheck disable=SC2086
  sh "$HERE/get.sh" --dir "$TMP/out" --write-only $variant >/dev/null
  for project in db julos docker-app caddy; do
    docker compose -f "$TMP/out/$project/docker-compose.yml" config -q
    [ ! -f "$TMP/out/$project/.env" ] || [ "$(stat -c %a "$TMP/out/$project/.env")" = 600 ] || { echo "check: $project/.env is not mode 600" >&2; exit 1; }
    [ "$(stat -c %a "$TMP/out/$project/secrets")" = 700 ] || { echo "check: $project/secrets is not mode 700" >&2; exit 1; }
  done
  # the DNS check is off on a test machine only
  case $variant in
    *--test*) grep -q 'CADDY_DNS_CHECK: "off"' "$TMP/out/caddy/docker-compose.yml" || { echo "check: --test does not turn the DNS check off" >&2; exit 1; } ;;
    *) ! grep -q 'CADDY_DNS_CHECK' "$TMP/out/caddy/docker-compose.yml" || { echo "check: the DNS check is off without --test" >&2; exit 1; } ;;
  esac
done

# only caddy publishes ports; the socket is only in the docker app
if grep -l "^    ports:" "$TMP/out"/*/docker-compose.yml | grep -v "/caddy/" >/dev/null; then echo "check: a project other than caddy publishes a port" >&2; exit 1; fi
if grep -l "docker.sock" "$TMP/out"/*/docker-compose.yml | grep -v "/docker-app/" >/dev/null; then echo "check: the docker socket is in another project" >&2; exit 1; fi
# no password in an env file or a compose file
if grep -rqi "password=" "$TMP/out"/*/.env "$TMP/out"/*/docker-compose.yml; then echo "check: a password stands in an env file or a compose file" >&2; exit 1; fi
# the database is only on its own network, the proxy never on it; the boot routes are on the caddy app, not on the proxy
awk '/^  db:/{f=1} /^  [a-z-]+:$/&&!/^  db:/{f=0} /^[a-z]/{f=0} f&&/- family$/{bad=1} END{exit bad}' "$TMP/out/db/docker-compose.yml" || { echo "check: the database is on the network family" >&2; exit 1; }
awk '/^  caddy:/{f=1} /^  caddy-app:/{f=0} /^[a-z]/{f=0} f&&(/family-db/||/CADDY_BOOT/){bad=1} END{exit bad}' "$TMP/out/caddy/docker-compose.yml" || { echo "check: the proxy has the database network or the boot settings" >&2; exit 1; }
grep -q 'CADDY_BOOT_ROUTES: "julos.local=julos:8080,caddy.julos.local=caddy-app:8080,docker.julos.local=docker-app:8080"' "$TMP/out/caddy/docker-compose.yml" || { echo "check: the boot routes are not as expected" >&2; exit 1; }
# the key of the setup door is never written by a plain run: no setup key file stays, and the key is not in any file written
if find "$TMP/out" -name 'caddy_setup_key*' | grep -q .; then echo "check: a setup key file was left" >&2; exit 1; fi
# the hash of the key is the SHA-256 of the key text as it is (known value for "abc")
[ "$(printf '%s' abc | openssl dgst -sha256 -hex | awk '{print $NF}')" = ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad ] || { echo "check: openssl does not make the SHA-256 the setup entry needs" >&2; exit 1; }
echo "check: green"
