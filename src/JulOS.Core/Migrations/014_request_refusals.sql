-- A person whose request to join an app was turned away may ask again after 24 hours (RequestAppAccess): the owner's refusal leaves its time here, one row per person and app.
create table app_request_refusals (
  user_id     uuid not null references users (id) on delete cascade,
  app_id      uuid not null references oidc_apps (id) on delete cascade,
  refused_at  timestamptz not null,
  primary key (user_id, app_id)
);
