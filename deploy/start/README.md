# Start on a new server

One command sets up JulOS, the Docker app, Caddy and one PostgreSQL on a Linux server that has Docker, already linked to each other. This is a draft: some parts of the other apps are still to come (see the end).

## What you need

- A Linux server with Docker and `docker compose`, and `openssl`.
- The right to use Docker (root, or a member of the `docker` group), and to write to the folder you choose.
- For the name `julos.local` on your home network: avahi on the server, or any machine that can announce the name.

## Run it

```sh
sh get.sh
```

It asks nothing. Options:

- `--dir DIR` the folder for the files (default `/opt/juloc`).
- `--catalog URL` the address of the app catalog the Docker app reads.
- `--test` for test machines: Caddy says "this name points to the server" without asking DNS (`CADDY_DNS_CHECK=off`), so a made-up name such as `example.test` can be set up. Until you have a domain the proxy uses its own certificates anyway.

The versions of the images are pinned at the top of the script. The environment may name other tags (`JULOS_TAG`, `DOCKER_APP_TAG`, `CADDY_APP_TAG`, `CADDY_PROXY_TAG`); the nightly test does. The JulOS tag must be one that has the command `setup-key`.

At the end it prints the address (`https://julos.local`, and the server's own address as a fallback) and the setup code. Open the address; the browser warns once because the certificate is the server's own. Enter the setup code to make the first account. If avahi is on the server, the script writes its files and tells you to reload it once; otherwise it prints one line to run so that the name `julos.local` is known on your network.

You can run the script again: it keeps the passwords and the data, links no app twice (a file `.linked` in the project folder marks it), never replaces a link that still waits for its app, and starts what is not running.

## What it makes

In the folder (one project each, every one with its own `docker-compose.yml`):

| Folder | What |
|---|---|
| `db` | PostgreSQL 18, no port, one role and one database per app |
| `julos` | JulOS |
| `docker-app` | the Docker app (it may use the Docker socket) |
| `caddy` | Caddy: the app that manages the proxy, and the proxy, which alone opens the ports 80 and 443 |
| `backup` | where the Docker app keeps copies |

Each app's database password is a file in `<project>/secrets/` (the folder is mode 700), mounted read-only into its container. The `.env` files hold no secret. The projects share the Docker network `family` (the apps and the proxy); the database is only on `family-db`, which the three apps join. The Docker app and Caddy find their link to JulOS ready at their first start.

**The setup key.** For Caddy the script also makes a key for Caddy's one-time setup door (the first domain and the first names). The SHA-256 of the key goes into Caddy's `install.json`; the key itself goes to JulOS with the command `setup-key`, which seals it like the key of any app and refuses once an account exists. The script deletes the key file at once; nothing keeps the key but JulOS's database (sealed) and, as a hash, Caddy's. The setup page that uses it is still to come; until then `docker compose -p julos exec julos dotnet JulOS.dll setup-domain --domain DOMAIN --mode names --name os=julos:8080` hands Caddy a domain (before the first account exists) and `... setup-domain --status` shows how far each name is.

## Check without starting

```sh
sh check.sh
```

Writes the files into a throwaway folder and asks `docker compose config` about each.

## Remove it

For each project (`caddy`, `docker-app`, `julos`, `db`), in the folder of the project:

```sh
docker compose down -v
```

`-v` also deletes its data (the database, the keys of the app). Without it the data stays. Then remove the network and the folder:

```sh
docker network rm family family-db
rm -rf /opt/juloc
```

## The nightly test

`.github/workflows/e2e-nightly.yml` runs the whole path every night at 03:00 UTC on a clean GitHub runner, and by hand (`gh workflow run e2e-nightly.yml --ref BRANCH`): it builds JulOS from the commit, takes the newest dev images of the Docker app and Caddy, runs `get.sh --dir ... --test`, and checks that everything is healthy, that the setup code is in the log, that `https://julos.local` answers with Caddy's own root certificate and shows the setup page, that the Docker app and Caddy are linked, that JulOS holds the sealed setup key, and that the setup door takes `example.test` in mode `names` until every route is live. On a failure it uploads the logs.

What it cannot do yet (skipped steps in the workflow): install an app from the store, update an app, and move the stack to another machine. They need parts of the Docker app that are not there.

## Still to come

- The setup page that guides the first domain (wildcard mode with a DNS provider included); the owner's mockup is awaited. The services `StartDomainSetup` and `ReadDomainSetup` and the client of Caddy's door are ready.
- Store install, update and move in the nightly test (see above).
- The proxy's settings `CADDY_BOOT_UPSTREAM` and `CADDY_ACME_ISSUER` and the Docker app's `DOCKER_CATALOG_URL` are named by the script; the apps have to read them.
