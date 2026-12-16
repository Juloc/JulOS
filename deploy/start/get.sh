#!/bin/sh
# JulOS start package (draft): one command on a fresh Linux server with Docker brings up JulOS, the Docker app, Caddy and one PostgreSQL,
# linked to each other, and prints the address and the setup code. Needs POSIX sh, docker compose and openssl; asks nothing.
#
#   sh get.sh [--dir DIR] [--catalog URL] [--test] [--write-only]
#
#   --dir DIR       where the files go (default /opt/juloc): one folder per project, each with its compose file and its .env (mode 600)
#   --catalog URL   the address of the app catalog the Docker app reads (DOCKER_CATALOG_URL); without it the Docker app uses its own file
#   --test          for the test machines: Caddy answers "the name points to this server" without asking DNS (CADDY_DNS_CHECK=off), so a made-up
#                   name such as example.test can be set up; until a domain exists the proxy always uses its own certificate authority
#   --write-only    write the files and stop (what deploy/start/check.sh uses); nothing is started
set -eu

# ---- the pinned versions (look them up again before a release: the tags of ghcr.io/juloc/<name>) ----
# The environment may name another tag (the nightly test builds JulOS from the checkout and passes its tag). Caddy 1.0.0-dev.11 is the first with the setup door.
# JulOS needs the command setup-key (decision 128): a tag older than the one that has it stops the first start at that step.
JULOS_TAG=${JULOS_TAG:-1.0.1-dev.12}
DOCKER_APP_TAG=${DOCKER_APP_TAG:-0.2.1-dev.21}
CADDY_APP_TAG=${CADDY_APP_TAG:-1.0.0-dev.11}
CADDY_PROXY_TAG=${CADDY_PROXY_TAG:-1.0.0-dev.11}
POSTGRES_TAG=18
# ---- the addresses until a domain exists (the owner's decision: JulOS answers at home as julos.local) ----
HUB_NAME=julos.local
DOCKER_ORIGIN=https://docker.julos.local
CADDY_ORIGIN=https://caddy.julos.local
HUB_INNER=http://julos:8080
CADDY_INNER=http://caddy-app:8080   # where JulOS calls Caddy's setup door (inside the network)
SETUP_NAME=julos-setup              # the name of the setup key at Caddy
NETWORK=family          # HTTP between the apps and the proxy
DB_NETWORK=family-db    # the database only: the app projects join it, the proxy does not

DIR=/opt/juloc
CATALOG=
WRITE_ONLY=0
TEST=0
while [ $# -gt 0 ]; do
  case $1 in
    --dir) [ $# -ge 2 ] || { echo "get.sh: --dir needs a folder" >&2; exit 2; }; DIR=$2; shift 2 ;;
    --catalog) [ $# -ge 2 ] || { echo "get.sh: --catalog needs an address" >&2; exit 2; }; CATALOG=$2; shift 2 ;;
    --test) TEST=1; shift ;;
    --write-only) WRITE_ONLY=1; shift ;;
    *) echo "get.sh: unknown argument: $1" >&2; echo "usage: sh get.sh [--dir DIR] [--catalog URL] [--test] [--write-only]" >&2; exit 2 ;;
  esac
done

command -v openssl >/dev/null 2>&1 || { echo "get.sh: openssl is needed" >&2; exit 1; }
if [ "$WRITE_ONLY" = 0 ]; then
  docker compose version >/dev/null 2>&1 || { echo "get.sh: docker compose is needed" >&2; exit 1; }
fi

umask 077
mkdir -p "$DIR/db" "$DIR/julos" "$DIR/docker-app" "$DIR/caddy" "$DIR/backup"

# the passwords live in files, one per project: <project>/secrets/db_password. The folder is mode 700 (only the one who runs this script gets in);
# the file is mode 444 inside it, because the app in its container is not root and reads it through the read-only mount (Compose secret)
getpw() { [ -f "$1" ] && head -n 1 "$1" || true; }
newpw() { openssl rand -hex 24; }
putsecret() { # project name value
  mkdir -p "$DIR/$1/secrets"; chmod 700 "$DIR/$1/secrets"
  rm -f "$DIR/$1/secrets/$2"; printf '%s\n' "$3" > "$DIR/$1/secrets/$2"; chmod 444 "$DIR/$1/secrets/$2"
}

# made once, kept at a second run (the database holds the same passwords)
PG_ADMIN=$(getpw "$DIR/db/secrets/postgres_password"); [ -n "$PG_ADMIN" ] || PG_ADMIN=$(newpw)
JULOS_PW=$(getpw "$DIR/julos/secrets/db_password"); [ -n "$JULOS_PW" ] || JULOS_PW=$(newpw)
DOCKER_PW=$(getpw "$DIR/docker-app/secrets/db_password"); [ -n "$DOCKER_PW" ] || DOCKER_PW=$(newpw)
CADDY_PW=$(getpw "$DIR/caddy/secrets/db_password"); [ -n "$CADDY_PW" ] || CADDY_PW=$(newpw)
putsecret db postgres_password "$PG_ADMIN"
putsecret julos db_password "$JULOS_PW"
putsecret docker-app db_password "$DOCKER_PW"
putsecret caddy db_password "$CADDY_PW"

# the .env files hold no secret any more (the connection without its password); still mode 600
printf 'BASE_DB=Host=db;Database=julos;Username=julos\nBASE_DB_PASSWORD_FILE=/run/secrets/db_password\n' > "$DIR/julos/.env"
printf 'BASE_DB=Host=db;Database=docker_app;Username=docker_app\nBASE_DB_PASSWORD_FILE=/run/secrets/db_password\n' > "$DIR/docker-app/.env"
printf 'BASE_DB=Host=db;Database=caddy;Username=caddy\nBASE_DB_PASSWORD_FILE=/run/secrets/db_password\n' > "$DIR/caddy/.env"
chmod 600 "$DIR"/julos/.env "$DIR"/docker-app/.env "$DIR"/caddy/.env

NETWORKS="
networks:
  $NETWORK:
    external: true
  $DB_NETWORK:
    external: true
"
SECRET="
secrets:
  db_password:
    file: ./secrets/db_password
"

cat > "$DIR/db/docker-compose.yml" <<YML
# The one PostgreSQL of the start package: no port; only the network $DB_NETWORK reaches it, and only the app projects join that.
# One role and one database per app (get.sh makes them).
name: db

services:
  db:
    image: postgres:$POSTGRES_TAG
    restart: unless-stopped
    environment:
      POSTGRES_PASSWORD_FILE: /run/secrets/postgres_password
    secrets:
      - postgres_password
    volumes:
      - db:/var/lib/postgresql
    networks:
      - $DB_NETWORK
$NETWORKS
secrets:
  postgres_password:
    file: ./secrets/postgres_password

volumes:
  db:
YML

cat > "$DIR/julos/docker-compose.yml" <<YML
# JulOS, the sign-in centre and the desk. No port: Caddy brings people to it.
name: julos

services:
  julos:
    image: ghcr.io/juloc/julos:$JULOS_TAG
    restart: unless-stopped
    env_file: .env
    secrets:
      - db_password
    volumes:
      - data:/data
    networks:
      - $NETWORK
      - $DB_NETWORK
$NETWORKS$SECRET
volumes:
  data:
YML

CATALOG_LINE=""
[ -z "$CATALOG" ] || CATALOG_LINE="      DOCKER_CATALOG_URL: \"$CATALOG\""
cat > "$DIR/docker-app/docker-compose.yml" <<YML
# The Docker app. It holds the Docker socket: it is the one stack that may. Copies of removed apps go to $DIR/backup.
name: docker-app

services:
  docker-app:
    image: ghcr.io/juloc/docker-app:$DOCKER_APP_TAG
    restart: unless-stopped
    env_file: .env
    environment:
      DOCKER_PROTECTED: "julos,caddy,docker-app,db"
      DOCKER_BACKUP_DIR: "/backup"
$CATALOG_LINE
    secrets:
      - db_password
    volumes:
      - data:/data
      - /var/run/docker.sock:/var/run/docker.sock
      - $DIR/backup:/backup
    networks:
      - $NETWORK
      - $DB_NETWORK
$NETWORKS$SECRET
volumes:
  data:
YML

# only on test machines: the status of a setup says "seen" for every name without asking DNS
DNS_LINE=""
[ "$TEST" = 0 ] || DNS_LINE="      CADDY_DNS_CHECK: \"off\""
# the proxy's first routes: the names of the three apps and the service that answers each (the caddy app makes the real ones afterwards)
BOOT_ROUTES="$HUB_NAME=julos:8080,caddy.$HUB_NAME=caddy-app:8080,docker.$HUB_NAME=docker-app:8080"
cat > "$DIR/caddy/docker-compose.yml" <<YML
# Caddy: the app that manages the proxy (caddy-app) and the proxy itself (caddy), which alone publishes the ports 80 and 443 and shares
# the admin socket (volume shared, /run/caddy) with the app. Until a domain exists the proxy makes its own certificates (internal) and
# sends everything to JulOS; the settings for that belong to the app.
name: caddy

services:
  caddy-app:
    image: ghcr.io/juloc/caddy:$CADDY_APP_TAG
    restart: unless-stopped
    env_file: .env
    environment:
      CADDY_BOOT_UPSTREAM: "julos:8080"
      CADDY_ACME_ISSUER: "internal"
      CADDY_BOOT_ROUTES: "$BOOT_ROUTES"
$DNS_LINE
    secrets:
      - db_password
    volumes:
      - data:/data
      - shared:/run/caddy
    networks:
      - $NETWORK
      - $DB_NETWORK

  caddy:
    image: ghcr.io/juloc/caddy-proxy:$CADDY_PROXY_TAG
    restart: unless-stopped
    ports:
      - "80:80"
      - "443:443"
      - "443:443/udp"
    volumes:
      - caddy:/data
      - shared:/run/caddy
    networks:
      - $NETWORK
$NETWORKS$SECRET
volumes:
  data:
  caddy:
  shared:
YML

if [ "$WRITE_ONLY" = 1 ]; then echo "get.sh: files written to $DIR (nothing started)"; exit 0; fi

# ---- the start ----
dc() { _p=$1; shift; docker compose -p "$_p" -f "$DIR/$_p/docker-compose.yml" "$@"; }

for n in "$NETWORK" "$DB_NETWORK"; do docker network inspect "$n" >/dev/null 2>&1 || docker network create "$n" >/dev/null; done

echo "Starting the database ..."
dc db up -d
i=0
until dc db exec -T db pg_isready -h 127.0.0.1 -U postgres >/dev/null 2>&1; do
  i=$((i + 1)); [ $i -le 60 ] || { echo "get.sh: the database did not start" >&2; exit 1; }
  sleep 2
done

# one role and one database per app; the password goes in through standard input, never on a command line
mkdb() { # role database password
  dc db exec -T db psql -U postgres -v ON_ERROR_STOP=1 -q >/dev/null <<SQL
\set pw '$3'
\set role '$1'
\set dbname '$2'
SELECT format('CREATE ROLE %I LOGIN PASSWORD %L', :'role', :'pw') WHERE NOT EXISTS (SELECT FROM pg_roles WHERE rolname = :'role') \gexec
ALTER ROLE :"role" PASSWORD :'pw';
SELECT format('CREATE DATABASE %I OWNER %I', :'dbname', :'role') WHERE NOT EXISTS (SELECT FROM pg_database WHERE datname = :'dbname') \gexec
SQL
}
mkdb julos julos "$JULOS_PW"
mkdb docker_app docker_app "$DOCKER_PW"
mkdb caddy caddy "$CADDY_PW"

echo "Starting JulOS ..."
dc julos up -d
i=0
while [ "$(docker inspect --format '{{.State.Health.Status}}' "$(dc julos ps -q julos)" 2>/dev/null || echo none)" != healthy ]; do
  i=$((i + 1)); [ $i -le 90 ] || { echo "get.sh: JulOS did not become healthy; look: docker compose -p julos logs julos" >&2; exit 1; }
  sleep 2
done

IP=$(hostname -I 2>/dev/null | awk '{print $1}')
[ -n "$IP" ] || IP="<server-ip>"
HUB=https://$HUB_NAME

# the install codes: JulOS makes them, the apps present them at their first start (install.json in their data folder)
# The setup key (decision 128): Caddy's install.json carries the SHA-256 of a key and JulOS keeps the key itself, sealed, for Caddy's one-time setup door.
# The key lies in a file only for the moment JulOS reads it (mode 444 inside the folder julos/secrets, which is mode 700) and is deleted at once.
sha256hex() { printf '%s' "$1" | openssl dgst -sha256 -hex | awk '{print $NF}'; }
KEYFILE=$DIR/julos/secrets/caddy_setup_key
trap 'rm -f "$KEYFILE"' EXIT INT TERM
setup_key() { # key: hands it to JulOS (the command refuses once any account exists, and stores nothing then)
  rm -f "$KEYFILE"; printf '%s\n' "$1" > "$KEYFILE"; chmod 444 "$KEYFILE"
  _t=""; command -v timeout >/dev/null 2>&1 && _t="timeout 120"
  # shellcheck disable=SC2086
  $_t docker compose -p julos -f "$DIR/julos/docker-compose.yml" run --rm -T --no-deps -v "$KEYFILE:/run/secrets/caddy_setup_key:ro" julos \
    setup-key --app caddy --key-file /run/secrets/caddy_setup_key --origin "$CADDY_ORIGIN" --inner "$CADDY_INNER" >/dev/null
  _rc=$?
  rm -f "$KEYFILE"
  return $_rc
}
link() { # project service app origin uid [setup]
  [ ! -f "$DIR/$1/.linked" ] || { echo "$3 is linked already."; return 0; }
  dc "$1" up --no-start
  # an install.json that still waits for its first start is never replaced (its code is still good for a while)
  if docker run --rm -v "$1_data:/data" "postgres:$POSTGRES_TAG" test -f /data/install.json; then echo "$3 has its link waiting."; return 0; fi
  _err=$(mktemp)
  if _code=$(dc julos exec -T julos dotnet JulOS.dll install-code --app "$3" --origin "$4" --hub "$HUB" --hub-inner "$HUB_INNER" 2>"$_err"); then
    _setup=""
    if [ "${6:-}" = setup ]; then
      _key=$(newpw)
      setup_key "$_key" || { echo "get.sh: JulOS did not take the setup key for $3 (look: docker compose -p julos -f $DIR/julos/docker-compose.yml logs julos)" >&2; rm -f "$_err"; exit 1; }
      _setup=$(printf ',"setup":{"name":"%s","key_hash":"%s"}' "$SETUP_NAME" "$(sha256hex "$_key")")
      _key=""
    fi
    printf '{"hub":"%s","origin":"%s","code":"%s","hubInner":"%s"%s}' "$HUB" "$4" "$_code" "$HUB_INNER" "$_setup" \
      | docker run --rm -i -v "$1_data:/data" "postgres:$POSTGRES_TAG" sh -c "umask 077; cat > /data/install.json && chown $5 /data/install.json"
  elif grep -q "already_set_up\|link.already_linked" "$_err"; then
    echo "$3: JulOS has an account or a link already; nothing to make."
  else
    cat "$_err" >&2; rm -f "$_err"; echo "get.sh: no install code for $3" >&2; exit 1
  fi
  rm -f "$_err"; : > "$DIR/$1/.linked"
}
link docker-app docker-app docker-app "$DOCKER_ORIGIN" 0
link caddy caddy-app caddy-app "$CADDY_ORIGIN" 1654 setup

echo "Starting the Docker app and Caddy ..."
dc docker-app up -d
dc caddy up -d

# the setup code of JulOS is in its log; it is made at the start of JulOS and lasts until the first account is made
CODE=$(dc julos logs julos 2>/dev/null | sed -n 's/.*enter this setup code: \([A-Z0-9-]*\).*/\1/p' | tail -n 1)

# the name julos.local on the home network (mDNS): the host's avahi, when it is there
AVAHI_NOTE=""
if [ -d /etc/avahi/services ] && [ -w /etc/avahi/services ]; then
  umask 022
  cat > /etc/avahi/services/julos.service <<XML
<?xml version="1.0" standalone='no'?>
<!DOCTYPE service-group SYSTEM "avahi-service.dtd">
<service-group>
  <name>JulOS</name>
  <service><type>_https._tcp</type><port>443</port></service>
</service-group>
XML
  if [ -w /etc/avahi ]; then
    { grep -v " $HUB_NAME\$" /etc/avahi/hosts 2>/dev/null || true; printf '%s %s\n' "$IP" "$HUB_NAME"; } > /etc/avahi/hosts.new && mv /etc/avahi/hosts.new /etc/avahi/hosts
  fi
  AVAHI_NOTE="Written for avahi: /etc/avahi/services/julos.service and /etc/avahi/hosts. Reload it once: systemctl reload avahi-daemon"
else
  AVAHI_NOTE="To make the name known on your network, run on this server: avahi-publish -a -R $HUB_NAME $IP"
fi

echo
echo "JulOS is running."
echo "  Address:     $HUB   (the fallback: https://$IP; the browser warns once about the certificate)"
if [ -n "$CODE" ]; then echo "  Setup code:  $CODE   (open the address and enter it to make the first account)"
else echo "  Setup code:  none in the log (an account may exist already); look: docker compose -p julos -f $DIR/julos/docker-compose.yml logs julos"; fi
echo "  $AVAHI_NOTE"
