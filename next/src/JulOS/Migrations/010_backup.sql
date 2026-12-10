-- The backup (docs/ON-BASE.md step 9a, docs/BACKUP.md, decisions 70 and later). Two tables, one row each. The rows are the INSTALLATION's, not a person's (DATA-03 names the owner
-- of a row; here the owner is the installation itself, and only the owner of the centre reads or writes them: every service of the backup checks that, decision 70).
--   backup_status    what the last runs said: the daily backup (time, file, size, checksum, ok or the code of the failure), the second target and the weekly restore test. Never a secret.
--   backup_recovery  the recovery key: NOT the key itself (the server never keeps it) but the secret key of the server WRAPPED with it (AES-256-GCM, a key from HKDF-SHA256 of the recovery key's
--                    256 random bits). "wrapped" is the confirmed one that every backup puts next to the dump as secret.key.wrapped; "pending_wrapped" waits until the person says "I have saved it".
--                    Both are useless without the recovery key, which is why they may travel inside a dump (the dump is a copy of every table).
create table backup_status (
  id              boolean primary key default true check (id),
  last_at         timestamptz,
  last_file       text,
  last_bytes      bigint,
  last_sha256     text,
  last_ok         boolean,
  last_error      text,
  last_detail     text,
  copy_at         timestamptz,
  copy_target     text,
  copy_ok         boolean,
  copy_error      text,
  copy_detail     text,
  restore_at      timestamptz,
  restore_ok      boolean,
  restore_rows    bigint,
  restore_error   text,
  restore_detail  text
);

create table backup_recovery (
  id                  boolean primary key default true check (id),
  wrapped             bytea,
  created_at          timestamptz,
  confirmed_at        timestamptz,
  pending_wrapped     bytea,
  pending_created_at  timestamptz
);
