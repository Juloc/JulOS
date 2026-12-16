-- The error door (decision 133, docs/STORE-LINK.md): the apps of the family send JulOS their own error reports (POST /api/apps/errors, the right "report").
--   app_errors  one row per group of one app: the fingerprint is the app's own (16 hex characters); a new report of the same group adds its count and moves last_seen, first_seen stays.
--               Nothing but these fields is stored: no address of a caller, no person, no message text. frames are "Namespace.Type.Method:line" (at most 20).
--               Retention is a daily sweep (groups not seen for 30 days), and at most 500 groups per app (the oldest last_seen goes first); both are the code's (ErrorStore).
create table app_errors (
  app_id        uuid        not null references connected_apps (id) on delete cascade,
  fingerprint   text        not null check (fingerprint ~ '^[0-9a-f]{16}$'),
  kind          text        not null check (kind in ('exception', 'status')),
  type          text        not null check (char_length(type) between 1 and 200),
  path          text        check (path is null or (char_length(path) <= 200 and path like '/%')),
  status        integer     check (status is null or status between 100 and 599),
  source        text        check (source is null or char_length(source) <= 200),
  frames        text[]      not null default '{}' check (cardinality(frames) <= 20),
  app_version   text        not null check (char_length(app_version) between 1 and 50),
  base_version  text        not null check (char_length(base_version) between 1 and 50),
  first_seen    timestamptz not null,
  last_seen     timestamptz not null,
  count         bigint      not null check (count >= 1),
  primary key (app_id, fingerprint)
);
create index app_errors_last_seen on app_errors (app_id, last_seen desc);
create index app_errors_sweep on app_errors (last_seen);
