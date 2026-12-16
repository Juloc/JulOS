-- Foreign apps (decision 129, docs/STORE-LINK.md, docs/OIDC-CLIENTS.md): an app of another platform that the docker app installs from its catalog gets a standard sign-in client (oidc_apps.kind = 'standard') through the docker app's own door.
--   foreign_clients  one row per such client: the docker app's id of the app, its origin and its three paths (what the later read of the roles needs to change the client again), the HASH of its notify token, and the secret version the token belongs to
--                    (oidc_apps.secret_changed_at at the time the token was made: a new secret, from wherever, makes the token worthless). Deleted with the client.
create table foreign_clients (
  oidc_app_id        uuid primary key references oidc_apps (id) on delete cascade,
  app                text not null unique check (app ~ '^[a-z0-9][a-z0-9-]{1,39}$'),
  origin             text not null unique,
  callback           text not null,
  signed_out         text,
  backchannel        text,
  notify_hash        text not null unique,
  secret_version     timestamptz not null,
  created_at         timestamptz not null default now(),
  roles_read_at      timestamptz,
  roles_from_app     boolean not null default false
);
