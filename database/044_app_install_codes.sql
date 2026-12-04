-- SCOPE-HUB.md "5.2 install link": one-time install codes that the Docker app asks for (scope apps.install) and an app exchanges at its first start.
-- Only the hash of a code is stored. link_id is set when the code was exchanged (a replay with the right origin then revokes what it made).
alter table ai_apps drop constraint ai_apps_scopes_check;
alter table ai_apps add constraint ai_apps_scopes_check check (scopes <@ array['signin', 'notify', 'bindings', 'tools', 'statements', 'apps.install']::text[]);

create table app_install_codes (
  hash        text primary key,
  origin      text not null,
  request     text not null,
  issued_by   uuid not null references ai_apps (id) on delete cascade,
  created_at  timestamptz not null,
  expires_at  timestamptz not null,
  used_at     timestamptz,
  link_id     uuid references app_links (id) on delete set null
);
create index app_install_codes_origin on app_install_codes (lower(origin));
