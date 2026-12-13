-- The door for the AI app's tool calls (docs/ON-BASE.md step 4, decisions 22 to 27): the clients the AI app reports, what each may do in an app, the approvals a person is asked for,
-- the "yes for this chat" and the history of the door. The shapes follow the old JulOS (its migrations 029 and 041) where they exist, so the import of a backup is a copy.
--   tool_apps          the connected apps whose tools the AI app may reach: the address a statement is for (aud) and the id the app has itself (BaseAppOptions.Id, the claim "app" of a chat statement). One row per
--                      registered app of the centre; the owner sets it. (Until the app links of step 4 exist, this is what an app link would say.)
--   tool_clients       a client the AI app reports (X-Tool-Client): the person it belongs to, its kind (an outside agent, or the AI app's own assistant) and whether the person trusts it. No key of its own.
--   tool_client_apps   what a client may do in one app: read, or propose (it may ask the person for a write). No row is none.
--   tool_proposals     a write an agent asks the person to approve. The values are sealed with the key of the server, bound to the row, and wiped when the row ends. "chat" is the chat the request came from.
--   tool_chat_grants   the person's "yes for this chat": ALL normal tools of ONE app for ONE chat of ONE client, until the chat ends and 24 hours at most. "chat" is the derived id the AI app sends
--                      (a hash of its session, never the session itself). Never a value.
--   tool_audit         every call of the door: who, which tool, which app, a short result code. Never a value. Same shape as the old mcp_audit.
create table tool_apps (
  app_id    uuid primary key references oidc_apps (id) on delete cascade,
  origin    text not null,
  tool_app  text not null check (tool_app ~ '^[a-z0-9][a-z0-9_-]{0,63}$')
);
create unique index tool_apps_origin on tool_apps (lower(origin));

create table tool_clients (
  id            uuid primary key default gen_random_uuid(),
  user_id       uuid not null references users (id) on delete cascade,
  name          text not null,
  via_client    text not null unique,
  kind          text not null default 'agent' check (kind in ('agent', 'assistant')),
  trusted       boolean not null default false,
  active        boolean not null default true,
  created_at    timestamptz not null default now(),
  last_used_at  timestamptz
);
create unique index tool_clients_name on tool_clients (user_id, lower(name));

create table tool_client_apps (
  client_id  uuid not null references tool_clients (id) on delete cascade,
  app_id     uuid not null references oidc_apps (id) on delete cascade,
  level      text not null check (level in ('read', 'propose')),
  primary key (client_id, app_id)
);
create index tool_client_apps_app on tool_client_apps (app_id);

create table tool_proposals (
  id            uuid primary key default gen_random_uuid(),
  user_id       uuid not null references users (id) on delete cascade,
  client_id     uuid references tool_clients (id) on delete set null,
  client_name   text not null,
  app_id        uuid not null references oidc_apps (id) on delete cascade,
  app_name      text not null,
  tool          text not null check (length(tool) between 1 and 64),
  title         text,
  danger        text not null check (danger in ('routine', 'dangerous')),
  fingerprint   text not null check (length(fingerprint) = 43),
  args_sealed   bytea,
  preview       text,
  reason        text,
  chat          text check (chat ~ '^[A-Za-z0-9_-]{1,64}$'),
  state         text not null check (state in ('waiting', 'approved', 'used', 'done', 'failed', 'denied', 'expired', 'cancelled')),
  gone          boolean not null default false,
  stp           boolean not null default false,
  values_taken  boolean not null default false,
  result_code   text,
  notified      text,
  created_at    timestamptz not null default now(),
  decided_at    timestamptz,
  usable_until  timestamptz,
  used_at       timestamptz
);
create index tool_proposals_user on tool_proposals (user_id, created_at desc);
create unique index tool_proposals_open on tool_proposals (client_id, app_id, tool, fingerprint) where state in ('waiting', 'approved');

create table tool_chat_grants (
  id            uuid primary key default gen_random_uuid(),
  user_id       uuid not null references users (id) on delete cascade,
  client_id     uuid not null references tool_clients (id) on delete cascade,
  app_id        uuid not null references oidc_apps (id) on delete cascade,
  chat          text not null check (chat ~ '^[A-Za-z0-9_-]{1,64}$'),
  created_at    timestamptz not null default now(),
  expires_at    timestamptz not null,
  ended_at      timestamptz,
  ended_by      text check (ended_by in ('person', 'all', 'level', 'client', 'expired')),
  uses          integer not null default 0,
  last_used_at  timestamptz,
  check (expires_at > created_at and expires_at <= created_at + interval '24 hours')
);
-- one open grant for a person, client, app and chat (an expired one is ended before a new one is made)
create unique index tool_chat_grants_open on tool_chat_grants (user_id, client_id, app_id, chat) where ended_at is null;
create index tool_chat_grants_user on tool_chat_grants (user_id, created_at desc);

create table tool_audit (
  id           bigserial primary key,
  user_id      uuid not null references users (id) on delete cascade,
  at           timestamptz not null default now(),
  client_name  text not null,
  tool         text not null,
  app          text,
  result       text not null
);
create index tool_audit_user on tool_audit (user_id, id desc);
