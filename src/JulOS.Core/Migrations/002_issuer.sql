-- The sign-in centre (the OpenID Connect issuer the connected apps sign in through, docs/ON-BASE.md step 3b).
-- The shapes are those of the old JulOS (its migrations 024 and 025), so the import of an old backup is a copy and the apps notice nothing.
--   oidc_apps       the registered apps: client_id, only the SHA-256 of the secret (256 bits of randomness, never in the clear), exact return addresses, the roles the app knows
--   oidc_roles      one role per person and app; no row means no access (a person whose role here is admin has admin in every app, without a row, as the owner of the old JulOS had)
--   oidc_codes      codes of the authorization code flow: hash only, single use, 60 seconds at most, bound to the app, address, PKCE and the session
--   oidc_tokens     the access tokens for /oidc/userinfo (opaque, hash only, 5 minutes)
--   oidc_grants     one row per session and app that was given a token: the "sid" and whom it is about. When the session ends, the app gets the logout token for it.
--                   session_id and user_id are no foreign keys on purpose: the row must outlive the session and the account, so the app still hears that its session ends.
--   oidc_logouts    the queue of logout tokens (back-channel logout) with retries and result
--   oidc_keys       the signing keys (ES256): the public part in the clear, the private part sealed with the key of the app (SecretBox, the id of this row as associated data), only for the active key
-- Flow state (codes, access tokens, grants, the logout queue) is never carried over from an old JulOS; the apps, their roles and the keys are.
create table oidc_apps (
  id                   uuid primary key default gen_random_uuid(),
  name                 text not null,
  client_id            text not null unique,
  secret_hash          text not null,
  redirect_uris        text[] not null,
  post_logout_uris     text[] not null default '{}',
  backchannel_uri      text,
  roles                text[] not null,
  enabled              boolean not null default true,
  created_at           timestamptz not null default now(),
  secret_changed_at    timestamptz not null default now(),
  backchannel_private  boolean not null default false
);
create unique index oidc_apps_name_key on oidc_apps (lower(name));

create table oidc_roles (
  app_id   uuid not null references oidc_apps (id) on delete cascade,
  user_id  uuid not null references users (id) on delete cascade,
  role     text not null,
  primary key (app_id, user_id)
);

create table oidc_codes (
  hash            text primary key,
  app_id          uuid not null references oidc_apps (id) on delete cascade,
  user_id         uuid not null references users (id) on delete cascade,
  session_id      uuid not null,
  redirect_uri    text not null,
  code_challenge  text not null,
  nonce           text,
  scope           text not null,
  auth_time       timestamptz not null,
  expires_at      timestamptz not null,
  used_at         timestamptz
);
create index oidc_codes_expires_idx on oidc_codes (expires_at);

create table oidc_tokens (
  hash        text primary key,
  app_id      uuid not null references oidc_apps (id) on delete cascade,
  user_id     uuid not null references users (id) on delete cascade,
  session_id  uuid not null,
  code_hash   text not null,
  scope       text not null,
  expires_at  timestamptz not null
);
create index oidc_tokens_code_idx on oidc_tokens (code_hash);
create index oidc_tokens_expires_idx on oidc_tokens (expires_at);

create table oidc_grants (
  session_id  uuid not null,
  app_id      uuid not null references oidc_apps (id) on delete cascade,
  user_id     uuid not null,
  sub         uuid not null,
  user_name   text not null,
  sid         text not null,
  issued_at   timestamptz not null default now(),
  primary key (session_id, app_id)
);

create table oidc_logouts (
  id          bigint generated always as identity primary key,
  app_id      uuid not null references oidc_apps (id) on delete cascade,
  sub         uuid not null,
  user_name   text not null,
  sid         text not null,
  reason      text not null,
  created_at  timestamptz not null default now(),
  attempts    integer not null default 0,
  next_at     timestamptz not null default now(),
  done_at     timestamptz,
  result      text
);
create index oidc_logouts_open_idx on oidc_logouts (next_at) where done_at is null;

create table oidc_keys (
  id              uuid primary key default gen_random_uuid(),
  kid             text not null unique,
  alg             text not null,
  public_key      bytea not null,
  private_sealed  bytea,
  created_at      timestamptz not null default now(),
  retired_at      timestamptz
);
-- exactly one active key (two first requests at the same moment cannot make two)
create unique index oidc_keys_one_active on oidc_keys ((true)) where retired_at is null;
