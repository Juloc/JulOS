-- Standard OIDC clients (docs/OIDC-CLIENTS.md, decision 124): apps of other platforms that sign in with a stock OIDC client library and carry no base code.
--   oidc_apps.kind                         base (the apps of the family, unchanged) or standard (the new kind: a slug as client id, a signed access token, refresh tokens, RS256 by default)
--   oidc_apps.id_token_signed_response_alg ES256 (every existing app) or RS256: the key the tokens of that client are signed with
--   oidc_keys                              one active key PER ALGORITHM now (the EC key as before, an RSA key when a client needs it)
--   oidc_app_permissions                   the declaration of an app: the permission keys and the roles that hold them (the roles themselves, most powerful first, are oidc_apps.roles)
--   oidc_refresh                           refresh tokens (offline_access): only the hash, one row per token of a family, a used row stays until its family is gone so that a reuse is noticed
alter table oidc_apps add column kind text not null default 'base' check (kind in ('base', 'standard'));
alter table oidc_apps add column id_token_signed_response_alg text not null default 'ES256' check (id_token_signed_response_alg in ('ES256', 'RS256'));

drop index oidc_keys_one_active;
create unique index oidc_keys_one_active on oidc_keys (alg) where retired_at is null;

create table oidc_app_permissions (
  app_id  uuid not null references oidc_apps (id) on delete cascade,
  key     text not null,
  roles   text[] not null,
  primary key (app_id, key)
);

create table oidc_refresh (
  hash        text primary key,
  family      uuid not null,
  app_id      uuid not null references oidc_apps (id) on delete cascade,
  user_id     uuid not null references users (id) on delete cascade,
  session_id  uuid not null,
  scope       text not null,
  auth_time   timestamptz not null,
  created_at  timestamptz not null,
  expires_at  timestamptz not null,
  used_at     timestamptz
);
create index oidc_refresh_family_idx on oidc_refresh (family);
create index oidc_refresh_app_idx on oidc_refresh (app_id, user_id);
create index oidc_refresh_session_idx on oidc_refresh (session_id);
create index oidc_refresh_expires_idx on oidc_refresh (expires_at);
