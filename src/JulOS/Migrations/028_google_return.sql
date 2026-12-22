-- The one return address for the hub's Google client (decision 145; base CONTRACT.md "One return address for the hub's Google client", points 1 and 2). An app that uses JulOS's Google client registers the start of a connect here
-- (POST /api/apps/v1/google-return); Google then sends the browser to JulOS (GET /outside/google/callback), which takes the row in the same statement that finds it and passes the browser on to the registered origin of the app.
--   state_hash       SHA-256 (64 lower-case hex) of the state the app made. The state itself is never stored; a hash is stored once (409 while it is there).
--   connected_app_id the link that registered it: the callback asks again that it is alive and holds the right google. A link that is removed takes its rows with it.
--   origin           the registered origin of the link at the start: the ONE place the browser goes to, never anything from the request.
--   expires_at       ten minutes after created_at; a row is used once (the callback deletes it) and old rows are swept.
create table google_returns (
  state_hash        text primary key check (state_hash ~ '^[0-9a-f]{64}$'),
  connected_app_id  uuid not null references connected_apps (id) on delete cascade,
  origin            text not null,
  created_at        timestamptz not null,
  expires_at        timestamptz not null
);
create index google_returns_expires on google_returns (expires_at);

-- A person who was deleted (decision 146): the revoke that a linked app did not take is tried again for 24 hours, then dropped. It keeps only the id the apps knew the person by and the link; the two times and the count are the retry's own.
-- The row goes with its link.
create table google_revokes (
  connected_app_id  uuid not null references connected_apps (id) on delete cascade,
  sub               uuid not null,
  created_at        timestamptz not null,
  next_at           timestamptz not null,
  attempts          integer not null default 0,
  primary key (connected_app_id, sub)
);
