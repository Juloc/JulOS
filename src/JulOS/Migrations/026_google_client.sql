-- The ONE Google OAuth web client of this JulOS (decision 144, docs/STORE-LINK.md "The right google"): the owner enters it once at /settings/google, and every linked app that holds the hub right `google` may fetch it from
-- GET /api/apps/v1/google-client and use it when it has no client of its own. One row at most (the unique index on the constant).
--   client_id      the public id Google gave (it is not a secret, and it may appear in the history).
--   secret_sealed  the client secret, sealed by the base's SecretBox and bound to this row's id (the list SealedColumns knows it, so a restore opens it with the key that applies). It is never shown again after saving.
--   redirect_uris  the return addresses the client file (the "web" part of Google's client JSON) or the owner listed: the settings page compares each linked app's own return address with it. Empty = none known.
--   version        starts at 1 and grows by one every time the client id or the secret changes (an address list alone does not change it); the apps cache by it.
create table google_client (
  id             uuid primary key,
  client_id      text not null check (length(client_id) between 1 and 200),
  secret_sealed  bytea not null,
  redirect_uris  text[] not null default '{}',
  version        integer not null default 1 check (version >= 1),
  updated_at     timestamptz not null default now()
);
create unique index google_client_one on google_client ((true));
