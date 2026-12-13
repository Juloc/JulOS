# Switching the home server from the old JulOS to the new one (step 11)

The runbook of the switch. It needs the owner's explicit yes, which is given once for the whole switch. Nothing here is written with real addresses or names: the stack file, the host name of the home server and the public address are the owner's (they live in the stack and in the owner's notes, never in this repository).

Proven beforehand by step 10 (docs/STATE.md): an old backup restores with the old image, `import-accounts` brings it into the new JulOS, the new server signs a person in with password and code, and a backup of the new JulOS restores into an empty database with every sealed value opening.

## The idea

The old JulOS and its database are **never changed**. The new JulOS gets its own database on the shared PostgreSQL (`julos_next`, its own role), its own data volume (the backups lie in its folder `backup`). The import runs on the dev machine as in step 10; what comes to the home server is a backup of the **new** JulOS, which its own `backup restore` puts into the empty database. The stack's service `julos` then runs the new image with the new database and volumes, at the same network address, so Caddy needs no change. The way back is to put the service's four lines back.

## A. Preparation (no downtime, can be done days before)

1. **Image.** On the dev machine, from the repository root at the commit of `dev` that is switched (before the root move: from `next/`): `docker build -t julos-next:<short sha> .`, then `docker save julos-next:<short sha> | ssh <home server> docker load`. No public release is needed for it. A release (tag, GHCR image) comes later with its own yes.
2. **Database.** In the shared PostgreSQL (the `db` service of the JulOS stack, as the OS user `postgres` over the socket):
   - Create a role `julos_next` with a random password, and the database `julos_next` owned by it.
   - Allow the role in `pg_hba.conf` from the same fixed address the service `julos` has today, then reload.
   - The password goes into a file `pgpass` in the new data volume (one line, mode 0600, owned by the app's user 1654), exactly as the old service reads `/data/pgpass`.
3. **Volumes.** Create `julos_next_data`, owned by uid 1654. It is new; the old `julos_data` and `julos_backup` stay as they are.

## A2. Rehearsal on a real copy, on the home server itself (before the switch)

Since 10 Dec the import changed (two agents per machine; every imported agent is a legacy row; migration 011). A new rehearsal with real data is needed before the switch. The real data and the old `secret.key` never leave the home server, so the rehearsal runs there. It needs the owner's yes for the shell on the home server. Nothing of the live stack is changed. Everything is a throwaway with the label `agent.chat=switch-rehearsal`.

1. Run `backup create` in the old container. The new dump stays in the old backup volume.
2. Create a throwaway network and three throwaway PostgreSQL 18 containers (`old`, `new`, `check`) without published ports. Create a throwaway volume for the new data.
3. **Old side.** Run the old image once, with the old backup volume mounted read-only and a copy of the old data volume (holding `secret.key`), and `backup restore` into `old`. It must end with `restore: ok`.
4. **Import.** Run the new image (`julos-next:<short sha>`) with `import-accounts` from `old` into `new`, on the throwaway data volume, which makes the new key. Check the counts: every line adds up. Each machine with an agent has exactly one agent row, with `legacy = true` and role `host` or `desktop` (migration 011).
5. **Backup of the new side.** Run the new image's `backup create`, then `backup restore` of that dump into `check`. It must end with `restore: ok` and "sealed values that open: N of N".
6. **Start the new image against `check`** on `127.0.0.1` of the home server only. `/api/health` must answer 200 with `db: true`. The import's emergency access gives a throwaway sign-in with password and code (as on 10 Dec). The machines page lists the imported machines, each marked "Beantwortet vom älteren Einzel-Agenten".
7. **Remove everything:** `docker rm -fv` the throwaway containers and `docker volume rm` the throwaway volumes (only those with the label), then shred the copy of the old data volume. Write the counts into the report, never the data.

## B. The switch (a few minutes without JulOS)

1. **Last old backup.** Run `docker exec <old container> dotnet JulOS.dll backup create`. Copy the new dump and the old `secret.key` into a private folder on the dev machine (mode 700, files 600), as in step 10.
2. **Stop the old service only.** Run `docker stop` on the julos container. The `db` service is the shared PostgreSQL of every app and keeps running. Never run `compose down` here.
3. **Import on the dev machine** (as in step 10):
   - Restore the old dump into a throwaway staging database with the old image.
   - Run `import-accounts` with the new image into a throwaway new database. Its data volume makes the NEW `secret.key`.
   - Run `backup create` with the new image.
   - Check the import's counts (every line adds up) and that the new backup's `.sha256` is right.
4. **Bring it to the home server.**
   - Copy the new dump and its `.sha256` into `backup/` inside `julos_next_data` (owner 1654, files 0600).
   - Copy the new `secret.key` into `julos_next_data`, mode 0600, owner 1654.
   - Run the new image once: `backup restore /data/backup/<dump>` against `julos_next`. The key is already in place, so no key changes. It must end with `restore: ok` and "sealed values that open: N of N".
5. **Change the service `julos` in the stack file**, nothing else:
   - `image:` becomes the new image.
   - The environment becomes `BASE_DB: Host=shared-db;Database=julos_next;Username=julos_next;Passfile=/data/pgpass`. `BASE_DATA` is `/data` in the image.
   - The volume becomes `julos_next_data:/data`; there is no backup volume (decision 104).
   - Networks, aliases and the fixed addresses stay.
   - Then `docker compose up -d julos`.
6. **Checks.**
   - `/api/health` answers 200 with `db: true`.
   - The sign-in page answers through its public address.
   - The log has no errors.
   - The 3 host agents reconnect by themselves: the same paths, and their token hashes were carried.
7. **Settings the owner sets once**, after the first sign-in with password and code (sessions are not carried):
   - `site.address`: the public address, which passkeys need. It is the same address as before, so imported passkeys keep working.
   - A new recovery key at `/settings/backup`, because the old one wrapped the old key.
   - A second backup target (a mounted folder on another disk), because the backups lie on the same disk as the data.
8. **Clean the dev machine.** Shred the old key copy, both dumps and the staging files, and remove the throwaway containers and volumes.

## C. The way back (any time in the 14 days)

1. Put the four lines of the service `julos` back as they were: the old image, the old `JULOS_DB`, and the volumes `julos_data` and `julos_backup`.
2. Run `docker compose up -d julos`. The old database and the old volumes were never touched, so the old JulOS is exactly as it was at step B.2. Whatever was changed in the new JulOS after the switch is not carried back.
3. After 14 days without a way back, and only with the owner's yes: drop the old database and remove the old volumes.

## What the new JulOS does not have on the day of the switch

- **Remote desktop, terminal and files.** These are separate apps now (remote, files). Until they are live, those features are gone.
- **The 7 saved connections.** They stay in the old database and move into the vault with the remote app.
- **The wallpaper.** It is not carried (see `docs/IMPORT-SETTINGS.md`).
- **Passkeys.** They work only once `site.address` is the old address. Until then, sign in with password and code.
