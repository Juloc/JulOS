# The backup of JulOS

For the owner. What is saved, where it goes, how to bring it back, and what you must keep safe. The reasons are in `docs/DECISIONS.md` (70 to 81).

## What you get

- **A daily backup** of the whole database at the set time (default 03:00, the server's clock). One file per day in the backup folder:
  `julos-db-20261207T020005Z.sql.gz` (the time is UTC) and beside it `julos-db-20261207T020005Z.sql.gz.sha256`
  (`sha256sum -c` reads it). Both are readable by the app's user only (mode 0600).
- **The backups are taken from one snapshot** of the database, so they are consistent even while people work.
- **Retention:** dumps older than `backup.keepDays` (14 by default, 1 to 90) are removed with their checksum file. The newest dump is
  never removed, and nothing that is not one of our dumps is ever touched.
- **A failure with the key files** (they cannot be written beside a good dump) is a failure of its own on the page ("The dump is written, but the key files beside it could not be"):
  the dump is kept and counted, the retention runs, and the next run tries the files again; it never makes a new dump every hour.
- **A second place** (optional): a folder, for example a mounted disk or share. Every dump is copied there, READ BACK and compared; a copy
  that does not match is deleted and reported. If that place is away, the next backup catches up. A failure there never makes the local backup fail.
- **A restore test once a week:** the newest dump is read into a throw-away schema of the database, the rows are counted and every secret
  is opened with the server's key. The schema is always dropped. The result is on the page.
- **The page** `Settings > Backup` (`/settings/backup`), for the owner of the centre only: the status of the last backup, the second place
  and the restore test, the list of dumps with their checksum state, "Back up now", the settings and the recovery key.
  A visit never reads the dumps: the checksum column says `noted` (the checksum file is there; the dump was not read again), `missing`, `does not match`
  (the checksum file is none), and `ok` only for the newest dump that the weekly restore test read in full after it was made. The full comparison is done by
  the run, the copy to the second place, the restore test and the restore (or by hand, see below).
- **"Back up now"** is finished and written to the history even when the browser goes away (a phone that sleeps, a proxy that gives up);
  only the stopping of the server cuts a run.

## Set up once

1. **Nothing to mount.** The backups go to `backup` inside the data folder (`/data/backup` in the container, so inside the volume `data`; OPS-01 allows no other
   volume). The server makes the folder itself, private. It lies on the same disk as the data, and the page says so: against a lost disk
   only a second place on another disk helps (step 3).
2. **Make the recovery key** on the page (a step that asks for your proof): 52 characters in groups of four. It is shown ONCE; save it
   (password manager, a printout in a safe place) or download the text file. Then press "Ich habe ihn gespeichert". The button names the key that was shown: if another key was made
   meanwhile (a second tab, a reload), the new one is **not** confirmed in its place, the page says so, and you look at the page again. Only a confirmed key counts:
   from then on every backup carries the file `secret.key.wrapped`, your secret key locked with the recovery key.
   The server does not keep the recovery key; if you lose it and the server, the backups cannot be opened (see below).
3. Optional: **a second place** (an absolute path inside the container that is mounted from another disk; the one way to get a copy off the disk of the data), shown under Settings.

## Why the key matters

Secrets in the database (authenticator secrets, signing keys, the vault, tokens) are sealed with the secret key (`secret.key` in the
data folder). A dump holds them sealed. **A dump without the key is a pile of locked boxes.** So you need two things together:

- the dump (in `/data/backup` or the second place), and
- the secret key: either the server's own `secret.key` (when you restore on the same installation), or **the recovery key plus
  `secret.key.wrapped`** (a new server).

The setting `backup.keyCopy` writes the key itself, plain, beside every dump. It is **weak**: whoever gets the folder gets the key
to everything in the dumps. It is off by default; switching it on asks for your proof and is logged. Switching it off removes the plain copies in the folder
and at the second place. Changing or clearing the second place takes the plain copy from the place that is left (only the file `secret.key`; the dumps stay).
If that place cannot be reached at that moment the page says so after saving: the plain key may still lie there, remove `secret.key` by hand. Prefer the recovery key.

## Bring a backup back

Stop the server first (the command works against the database directly). Then, in the container:

```
dotnet JulOS.dll backup restore /data/backup/julos-db-20261207T020005Z.sql.gz
dotnet JulOS.dll backup restore FILE --recovery-key            # asks for the recovery key, typing hidden
dotnet JulOS.dll backup restore FILE --recovery-key-file F     # the key in a text file
dotnet JulOS.dll backup restore FILE --key F                   # the secret key itself, as a file
dotnet JulOS.dll backup restore FILE --force                   # replace a database that already has rows
```

With no key option the server's own key applies (the same installation). On a new server with no key, the command asks for the recovery key
when `secret.key.wrapped` lies beside the dump.

**The restore is careful, in this order, and changes nothing until the end:**

1. the dump is checked against its `.sha256` (a mismatch is refused, nothing is read);
2. the key is found (a wrong recovery key stops here);
3. the restore runs in ONE transaction; before it is committed every sealed value is opened with the key that is to apply. If one does not
   open the whole restore is taken back (exit 3) and **the database and the key file stay as they were**;
4. the new key is written as `secret.key.new`, the restore commits, and the old key is kept as `secret.key.before-restore-<time>`
   next to the new `secret.key`. If the new key cannot be put in place after the commit, the command says so and ends with exit code 4 (see below).

**A dump of an older version restores with any newer version.** The restore works in two halves inside the one transaction: it drops the target's schema and builds it again only up to the migrations the dump knew, copies the rows in, and then runs the migrations the dump did not know, so their data steps also run on the restored rows (base decision 606; decision 108 here). The schema of the target is replaced in any case (with `--force` also its rows); an error takes it all back, schema included. A dump of a newer version than the running one is refused (`newer_version`).

A database that is not empty is replaced only with `--force`. The command prints a table of the rows per table and ends with `restore: ok`.
Exit codes, one meaning each:

| Code | Meaning | State |
|---|---|---|
| 0 | done | the database is restored, the key is in place |
| 1 | refused or failed | nothing changed |
| 2 | wrong call | nothing changed |
| 3 | the key does not fit the dump | taken back: the database and the key file are as they were |
| 4 | the database IS restored, but the key could not be put in place | the key of the backup waits as `secret.key.new` in the data folder: rename it to `secret.key` by hand before the server starts; do not restore again |

By hand (no JulOS needed): `gunzip -c FILE | less` is a text file of `COPY` blocks, one per table, readable with `psql`.
Check a dump yourself with `sha256sum -c FILE.sha256` in the folder.

`dotnet JulOS.dll backup create` makes one backup like the daily run does (also from a script or cron of the host).

## Settings (all on the page)

| Setting | Default | Meaning |
|---|---|---|
| `backup.enabled` | on | the daily run |
| `backup.time` | 03:00 | `HH:MM`, the server's clock |
| `backup.keepDays` | 14 | 1 to 90 |
| `backup.copyPath` | empty | the second place, an absolute folder that exists and may be written; not the backup or the data folder |
| `backup.keyCopy` | off | WEAK, see above |

## What to do when the page shows a problem

- **Folder not writable:** the server makes `data/backup` itself; give the data folder to the app's user. Nothing is saved until then.
- **Second place failed:** the code says why (not there, not writable, copy did not match). The local backup is fine; the next run catches up.
- **Restore test failed:** the backup may not come back as it should. Look at the code; run a backup now and look again; if it still fails, keep the older dumps and look at the log.
- After a start with no fresh backup the first run is 2 minutes later; after a failure the next try is in an hour.

## What is not in the backup

The files of the data folder other than the key (there are none that the app needs), the images, and everything outside the database. The key
is not in the dump: see above.
