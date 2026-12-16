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
- `--test` for test machines (for now the proxy uses its own certificates anyway, until you have a domain).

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

## Still to come

- The proxy's settings `CADDY_BOOT_UPSTREAM` and `CADDY_ACME_ISSUER` and the Docker app's `DOCKER_CATALOG_URL` are named by the script; the apps have to read them.
- A page that guides the first setup.
