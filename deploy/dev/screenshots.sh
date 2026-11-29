#!/usr/bin/env bash
# Die Bilder der README (docs/screenshots/README.md): ein eigener Wegwerf-Stack wie bei den Browser-Tests (deploy/dev/e2e.sh), nur mit erfundenen
# Namen (deploy/dev/e2e/screenshots.override.yaml) und ein paar erfundenen Dateien auf dem SSH-Ziel; der Runner (deploy/dev/e2e/tests/screenshots.mjs)
# richtet das Konto ein, legt Hosts und Verbindungen an und macht die Bilder. Danach werden sie verkleinert nach docs/screenshots kopiert.
# Aufruf: deploy/dev/screenshots.sh [Filter fuer die Bilder, z. B. phone]    Stack stehen lassen: SHOTS_KEEP=1    Aufraeumen: deploy/dev/screenshots.sh down
# Eigenes Compose-Projekt julos-shots und eigener Ordner ~/.cache/julos-shots (E2E_PROJECT, JULOS_E2E_STATE aendern das): kein Streit mit e2e.sh oder anderen Sitzungen.
set -euo pipefail
cd "$(dirname "$0")"
repo="$(cd ../.. && pwd)"
project="${E2E_PROJECT:-julos-shots}"
state="${JULOS_E2E_STATE:-${XDG_CACHE_HOME:-$HOME/.cache}/julos-shots}"
export E2E_OUT="$state/out" E2E_UID="$(id -u)" E2E_GID="$(id -g)"
# rootless Docker: root im Container ist der eigene Benutzer auf dem Host (sonst darf der Runner nicht nach $E2E_OUT schreiben)
if docker info -f '{{.SecurityOptions}}' 2>/dev/null | grep -q rootless; then E2E_UID=0 E2E_GID=0; fi
mkdir -p "$state"
if [ ! -f "$state/env" ]; then
  ( umask 077; printf 'DEV_DB_PASSWORD=%s\nDEV_TARGET_PASSWORD=%s\nDEV_SECRET_KEY=%s\n' "$(openssl rand -hex 16)" "$(openssl rand -hex 12)" "$(openssl rand -base64 32)" > "$state/env" )
fi
dc() { docker compose -p "$project" -f compose.yaml -f e2e/compose.override.yaml -f e2e/screenshots.override.yaml --env-file "$state/env" "$@"; }
quiet() { "$@" >>"$state/stack.log" 2>&1 || { echo "Fehlgeschlagen: $* (Ausgabe: $state/stack.log)" >&2; exit 1; }; }
teardown() { [ "${SHOTS_KEEP:-}" = 1 ] || dc --profile e2e down -v --remove-orphans >/dev/null 2>&1 || true; }

if [ "${1:-}" = down ]; then dc --profile e2e down -v --remove-orphans; exit; fi
command -v magick >/dev/null || { echo "ImageMagick (magick) fehlt: es erzeugt die Beispielfotos und verkleinert die Bilder." >&2; exit 1; }

rm -rf "$E2E_OUT"; mkdir -p "$E2E_OUT"; : > "$state/stack.log"
trap teardown EXIT
quiet dc up -d --build --quiet-pull
quiet dc --profile e2e build e2e

# Erfundene Dateien im Home des SSH-Ziels ("nas"), fuer das Bild der Dateien-App
demo="$state/demo"; rm -rf "$demo"; mkdir -p "$demo/Photos/2026 Summer" "$demo/Documents" "$demo/Backups" "$demo/Media"
# "Fotos": gezeichnete Landschaften (Himmel, Sonne, zwei Bergketten, See) in sechs Farbstimmungen
i=0
for p in "#8ec5fc #e0c3fc #6a5acd #483d8b #2f4f8f" "#ffb88c #ffd6a5 #b5651d #7a4b2a #3e5c76" "#a1c4fd #c2e9fb #3a7d44 #26532b #2a6f97" \
         "#f6d365 #fda085 #8e5572 #4a3054 #365f82" "#89f7fe #66a6ff #5b7f95 #34495e #1f6f8b" "#fbc2eb #a6c1ee #6d8b74 #3f5e4a #4c7fa3"; do
  read -r c1 c2 c3 c4 c5 <<<"$p"; i=$((i + 1))
  magick -size 960x640 gradient:"$c1-$c2" -fill '#fff6d5' -draw "circle $((200 + i * 90)),$((150 + i * 10)) $((240 + i * 90)),$((150 + i * 10))" \
    -fill "$c3" -draw "polygon 0,420 140,$((260 + i * 7)) 300,380 470,$((230 + i * 5)) 650,390 820,$((280 - i * 4)) 960,360 960,640 0,640" \
    -fill "$c4" -draw "polygon 0,480 200,$((380 + i * 3)) 380,470 560,$((400 - i * 2)) 760,480 960,430 960,640 0,640" \
    -fill "$c5" -draw 'rectangle 0,520 960,640' -blur 0x1.2 "$demo/Photos/2026 Summer/IMG_2026070$i.jpg"
done
cp "$demo/Photos/2026 Summer/IMG_20260705.jpg" "$demo/Photos/Lake.jpg"
printf '# Shopping\n\n- coffee\n- batteries (AA)\n- new HDMI cable\n' > "$demo/Documents/Notes.md"
printf 'Name,Size,Bought\nnas,4 TB,2025-02\nworkstation,1 TB,2024-11\n' > "$demo/Documents/Disks.csv"
magick -size 595x842 xc:white -fill '#333' -pointsize 28 -annotate +60+100 'Invoice 2026-031' -pointsize 16 -annotate +60+150 'Example Hardware Ltd., example.com' "$demo/Documents/Invoice 2026-031.pdf"
head -c 3000000 /dev/zero > "$demo/Backups/photos-2026-11-01.tar.zst"
head -c 1800000 /dev/zero > "$demo/Backups/photos-2026-11-15.tar.zst"
printf 'services:\n  jellyfin:\n    image: jellyfin/jellyfin\n    ports: ["8096:8096"]\n' > "$demo/docker-compose.yml"
quiet dc cp "$demo/." test-ssh:/config/
quiet dc exec -T test-ssh sh -c 'chown -R 1000:1000 /config/Photos /config/Documents /config/Backups /config/Media /config/docker-compose.yml'

# frische Datenbank (die Ersteinrichtung macht der Runner), Setup-Code aus dem Log des Servers
quiet dc stop julos
quiet dc exec -T postgres psql -q -U julos -d julos -c 'drop schema public cascade; create schema public;'
since=$(date -u +%Y-%m-%dT%H:%M:%S.%NZ)
quiet dc start julos
code=""
for _ in $(seq 1 60); do
  code=$(dc logs --since "$since" julos 2>&1 | sed -n 's/.*Setup-Code ein: \([A-Za-z0-9-]*\).*/\1/p' | tail -1)
  [ -n "$code" ] && break; sleep 1
done
[ -n "$code" ] || { echo "Kein Setup-Code im Log: der Server ist nicht hochgekommen (Log: docker compose -p $project logs julos)." >&2; exit 2; }

runner() { dc run --rm --no-deps -e E2E_SETUP_CODE="$code" e2e -c tests/screenshots.config.mjs "$@" 2>&1 | grep -v '^ Container ' || { echo "Bilder fehlgeschlagen (Fehlerbilder und Traces: $E2E_OUT/results)." >&2; exit 1; }; }
runner -g ' setup$'

# Je ein Host-Agent (Host-Modus, ueber das Stacknetz ohne TLS) in "workstation" und "nas", mit den Codes aus "setup"; nas (Alpine) bekommt dafuer python3
enrol() {  # Dienst, Code, Pfad des Agenten im Container
  dc exec -T -u root "$1" sh -c "pkill -f '[j]ulos-agent.py --host' || true"
  quiet dc exec -T -u root "$1" python3 "$3" --host --no-socket --allow-http --server http://julos:8080 --code "$2"
  dc exec -d -u root "$1" python3 "$3" --host --no-socket --allow-http
}
. "$E2E_OUT/agent-codes"
enrol rdp-target "$workstation" /opt/julos/julos-agent.py
quiet dc exec -T -u root test-ssh sh -c 'command -v python3 || apk add --no-cache python3'
quiet dc cp ../../tools/julos-agent.py test-ssh:/usr/local/bin/julos-agent.py
enrol test-ssh "$nas" /usr/local/bin/julos-agent.py

# Der Ziel-Desktop: Hintergrundbild von XFCE statt Schwarz, keine Symbole auf dem Desktop (gesetzt in der laufenden Sitzung, die "setup" geoeffnet hat)
quiet dc exec -T -u ubuntu rdp-target bash -c '
  pid=$(pgrep -u ubuntu xfdesktop | head -1); export $(tr "\0" "\n" < /proc/$pid/environ | grep -E "^(DBUS_SESSION_BUS_ADDRESS|DISPLAY)=")
  for m in $(xrandr --listmonitors | awk "NR>1{print \$NF}"); do
    xfconf-query -c xfce4-desktop -p /backdrop/screen0/monitor$m/workspace0/last-image -n -t string -s /usr/share/backgrounds/xfce/xfce-blue.jpg
    xfconf-query -c xfce4-desktop -p /backdrop/screen0/monitor$m/workspace0/image-style -n -t int -s 5
  done
  xfconf-query -c xfce4-desktop -p /desktop-icons/style -n -t int -s 0'
sleep 5   # die Agenten melden sich
runner -g "${1:- shot }" "${@:2}"

# verkleinern (256 Farben, ohne Metadaten) und in die Doku legen
mkdir -p "$repo/docs/screenshots"
for f in "$E2E_OUT"/screenshots/*.png; do
  magick "$f" -strip -dither None -colors 256 "PNG8:$repo/docs/screenshots/$(basename "$f")"
done
ls -l "$repo/docs/screenshots"/*.png
