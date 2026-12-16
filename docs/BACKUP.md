# The backup of JulOS

For the owner. What is saved, where it goes, how to bring it back, and what you must keep safe. The reasons are in `docs/DECISIONS.md` (70 to 81, and 134 for the formats).

## What you get

- **A daily backup** of the whole database at the set time (default 03:00, the server's clock). One file per day in the backup folder:
  `julos-db-20261207T020005Z.sql.gz.enc` (the time is UTC) and beside it `julos-db-20261207T020005Z.sql.gz.enc.sha256`
  (`sha256sum -c` reads it). Both are readable by the app's user only (mode 0600). The file is **encrypted** (see "The file formats" below); dumps from before decision 134 are named `.sql.gz` and are plain gzip.
- **The backups are taken from one snapshot** of the database, so they are consistent even while people work.
- **Retention:** dumps older than `backup.keepDays` (14 by default, 1 to 90) are removed with their checksum file. The newest dump is
  never removed, and nothing that is not one of our dumps is ever touched. The rule is the base's `BackupRetention` with JulOS's policy (`RetentionPolicy(KeepDays: backup.keepDays, NewestKept: 1, EveryInWindow: true)`, base decision 799): every dump of the window stays, as before. The same rule runs at the second place.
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
data folder), and since decision 134 the dump FILE is encrypted with the same key. **A dump without the key is a locked file, and what is in it is sealed twice.** So you need two things together:

- the dump (in `/data/backup` or the second place), and
- the secret key: either the server's own `secret.key` (when you restore on the same installation), or **the recovery key plus
  `secret.key.wrapped`** (a new server).

The setting `backup.keyCopy` writes the key itself, plain, beside every dump. It is **weak**: whoever gets the folder gets the key
to everything in the dumps. It is off by default; switching it on asks for your proof and is logged. Switching it off removes the plain copies in the folder
and at the second place. Changing or clearing the second place takes the plain copy from the place that is left (only the file `secret.key`; the dumps stay).
If that place cannot be reached at that moment the page says so after saving: the plain key may still lie there, remove `secret.key` by hand. Prefer the recovery key.

**With the key copy switched on the file encryption protects nothing against whoever holds the folder:** the plain `secret.key` lies next to the dumps, so a person who can read the folder reads the key and opens every dump. The encryption of the files helps only when the key is NOT beside them (the default, with the recovery key).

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

By hand (no JulOS needed): an OLD dump (`.sql.gz`) is read with `gunzip -c FILE | less`: a text file of `COPY` blocks, one per table, readable with `psql`.
A new dump (`.sql.gz.enc`) is first decrypted with any reader of RFC 8188 (`aes128gcm`) whose key is the 32 bytes of the secret key; what comes out is that same gzip. Check a dump yourself with `sha256sum -c FILE.sha256` in the folder.

`dotnet JulOS.dll backup create` makes one backup like the daily run does (also from a script or cron of the host).

## The file formats (decision 134)

| | Name | What it is | Written | Read |
|---|---|---|---|---|
| **Now** | `julos-db-<UTC time>.sql.gz.enc` | the base's `EncryptedStream` (RFC 8188 `aes128gcm`: a header of 16 bytes of salt, the record size 65536 and an empty key id, then records with a tag each) around the gzip of the dump text; the master key is the secret key of the server; every file has its own salt | yes, the only form | by its header |
| **Old, read-only** | `julos-db-<UTC time>.sql.gz` | the gzip of the dump text, no encryption of the file (the sealed values inside were sealed with the secret key, as they are now) | never again | by its header (`DumpFile.OpenOld`) |

- A file is told by its **header, not its name**: a file that starts with the gzip magic is OLD, everything else is read as an encrypted file, so a short or damaged one ends as "cut off" or "does not open with the key" and is never taken for text (a dump that was unpacked by hand is not read: pack it with `gzip` first). The restore, the weekly restore test and `backup restore` all go through `DumpFile.OpenAsync`.
- A new file is **decrypted as a stream** (the base's `DecryptAsync` into a pipe that the gzip reader reads): no plain copy of a dump ever lies on the disk, not at the restore and not at the weekly test, and no temporary file has to be swept. The text may end before the last record is checked, so the restore and the test ask for the check (`VerifiedAsync`) before they commit. Nothing of a new dump lies on the disk in plain form while it is written either (a pipe feeds the encryption); a fault of the file or the disk ends the dump at once. A message about a bad file never holds bytes of it.
- A key that does not open a new file stops the restore before anything is changed (exit 3, "the dump does not open with the key"); an old file is stopped by the check of the sealed values as before (also exit 3).
- **The old path is to be deleted** (`DumpFile.OpenOld`, `Form.Gzip`, `BackupRules.OldSuffix`, `Fixtures.MakeOldDumpAsync` and the tests that use the old form): in a later slice, once no old file can be left. Every file that was written before decision 134 leaves the folder (and the second place) with the retention, at the latest `backup.keepDays` (at most 90) days after the first encrypted dump; the newest dump always stays and is an encrypted one from the first run on. A copy that the owner keeps by hand is not seen by the retention: the owner is asked before the path goes.
- The recovery key and its file (`secret.key.wrapped`, first line `JULOS-KEY-WRAP 1`) did not change: the code is the base's `RecoveryKey` with `KeyWrapFormat("JULOS-KEY-WRAP 1", "julos-key-wrap-v1")`, and a test opens a wrapped file made by the old code (`tests/JulOS.Tests/Backup/fixtures/`, made-up keys; the old plain dump and the key file are made by the tests at run time, nothing else is committed).

## What was moved to the base (decision 134, base decision 792)

Removed from JulOS: `Logic/Backup/RecoveryKey.cs` (now `Base.Web.Backup.RecoveryKey`), `PathBackupTarget`, its `IBackupTarget`, `BackupTargetFile` and `BackupTargetException` (now the base's `FolderTarget`, `IBackupTarget`, `BackupTargetFile`, `BackupTargetException`), JulOS's own `BackupException` (the base's), and the plain-gzip writer. The second place keeps to JulOS's file names (`ownsName`), so a share with other files stays safe, and its faults keep the codes the page has texts for.

Not moved, because the base lacks it (to be added there first, never built here):
- **Retention.** `BackupRetention.ToDelete(sets, now)` has a fixed 30 days, the newest 3 and one set a day; JulOS has `backup.keepDays` (1 to 90) on its page, keeps every dump of the window and only the newest one always. It needs `keepDays` (and the number of newest dumps kept, and "one a day" off) as parameters.
- **Leftovers at the second place.** `FolderTarget` never lists or deletes a `.tmp` name; the leftover of a copy that was cut off is replaced by the next copy of the same dump (its `PutAsync` deletes a stale `.tmp`), but one of a dump the retention took away meanwhile stays. A way to list and delete its own temporary names would give back what the old target did: base decision 799 (`FolderTarget.CleanLeftoversAsync`); the place in `BackupRunner.SyncTargetAsync` carries a TODO for it.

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
