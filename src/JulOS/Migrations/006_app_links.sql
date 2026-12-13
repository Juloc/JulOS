-- App links and install codes (docs/ON-BASE.md step 4, decisions 32 to 36): what JulOS keeps BESIDE a connected app of the base (the table connected_apps of the base is the key, the rights and the address).
--   app_links          one row per connected app that JulOS made something for: the sign-in client (oidc_apps, null when it has none or was removed), the id the app says it has (the claim "app" of a chat statement), its origin,
--                      the app whose install made it (installed_by: the store, null for a link made on the consent page: only that one may replace it), the generation (every connect, reconnect and reinstall is a new one: a replayed
--                      install code revokes only the link of its own generation) and the entry the app has at the AI app (ai_remote_id, scope ai). The row goes with the connected app.
--   app_install_codes  the one-time codes that let an app link itself at its first start (jos_inst_..., 30 minutes, once, bound to ONE origin). Only the hash. issued_by: the connected app (the store) that asked for it, null for the
--                      owner's own (by hand on the centre's page); replace: the store says it may replace a live link it installed. What the code asks for is in the row (name, rights, the id of the app, the sign-in addresses and roles).
--                      connected_app_id and link_generation say what an exchange made, so a replay of that code can take back exactly that.
--   ai_entries_pending the entries at the AI app that could not be removed when the link ended (the AI app was not reached): tried again by the worker of the hour.
-- Rows of a connected app go with it; a code of an issuer goes with the issuer (its unused ones are removed by the link's change too).
create table app_links (
  connected_app_id  uuid primary key references connected_apps (id) on delete cascade,
  oidc_app_id       uuid references oidc_apps (id) on delete set null,
  app_id            text,
  origin            text not null,
  installed_by      uuid references connected_apps (id) on delete set null,
  generation        bigint not null default 1,
  ai_remote_id      uuid,
  linked_at         timestamptz not null default now()
);
create index app_links_oidc on app_links (oidc_app_id);

create table app_install_codes (
  hash              text primary key,
  origin            text not null,
  name              text,
  app_id            text,
  scopes            text[] not null,
  signin_redirect   text,
  signin_post_logout text,
  signin_roles      text,
  replace           boolean not null default false,
  issued_by         uuid references connected_apps (id) on delete cascade,
  created_by        uuid references users (id) on delete set null,
  created_at        timestamptz not null,
  expires_at        timestamptz not null,
  used_at           timestamptz,
  connected_app_id  uuid references connected_apps (id) on delete set null,
  link_generation   bigint
);
create index app_install_codes_origin on app_install_codes (lower(origin));

create table ai_entries_pending (
  remote_id   uuid primary key,
  created_at  timestamptz not null default now()
);

-- a link that ends ends the yes for a chat in its app
alter table tool_chat_grants drop constraint tool_chat_grants_ended_by_check;
alter table tool_chat_grants add constraint tool_chat_grants_ended_by_check check (ended_by in ('person', 'all', 'level', 'client', 'expired', 'chat_end', 'unlink'));
