-- The vault (decisions 41 to 45): a neutral encrypted store for connected apps, per app and per person, JSON documents under keys.
-- JulOS never reads the content: the value is the JSON text sealed with the base's SecretBox, bound to the row's id, so a row copied to another row does not open.
-- The rows belong to the app (connected_apps.id) AND the person; every statement names both (DATA-03). A revoked app keeps its row in connected_apps (only the key goes), so its entries stay;
-- a delete of the app or of the person takes the entries with it.
create table vault_entries (
  id          uuid primary key,
  app_id      uuid not null references connected_apps (id) on delete cascade,
  user_id     uuid not null references users (id) on delete cascade,
  key         text not null,
  version     int not null check (version > 0),
  value       bytea not null,
  size        int not null check (size >= 0),
  updated_at  timestamptz not null,
  unique (app_id, user_id, key)
);
