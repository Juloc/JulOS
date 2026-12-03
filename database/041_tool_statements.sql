-- Hub statements for app tools and the approval of writes by the person (docs/TOOL-STATEMENTS.md).
--   ai_apps.scopes      may also hold "statements": only the key of the AI app may ask JulOS to sign a statement (the server also checks the key comes from the AI app's own link).
--   mcp_clients.kind    "agent" (an outside agent such as Claude Code, which may have read text from outside) or "assistant" (the AI app's own assistant). Fixed when JulOS first sees the client.
--   mcp_clients.trusted the person's switch "trust this agent": a trusted client at level propose may use the app's freed tools without asking. Off is the start.
--   mcp_client_apps     the level of a client for one connected app (no row = none, like mcp_client_hosts): read, or propose (it may ask the person for a write).
--   tool_proposals      a write an agent asks the person to approve. The values (arguments) are sealed with the server key, bound to the row, and wiped when the row ends.
alter table ai_apps drop constraint ai_apps_scopes_check;
alter table ai_apps add constraint ai_apps_scopes_check check (scopes <@ array['signin', 'notify', 'bindings', 'tools', 'statements']::text[]);

alter table mcp_clients add column kind text not null default 'agent' check (kind in ('agent', 'assistant'));
alter table mcp_clients add column trusted boolean not null default false;

create table mcp_client_apps (
  client_id uuid not null references mcp_clients (id) on delete cascade,
  link_id   uuid not null references app_links (id) on delete cascade,
  level     text not null check (level in ('read', 'propose')),
  primary key (client_id, link_id)
);
create index mcp_client_apps_link on mcp_client_apps (link_id);

create table tool_proposals (
  id            uuid primary key default gen_random_uuid(),
  user_id       uuid not null references users (id) on delete cascade,
  client_id     uuid references mcp_clients (id) on delete set null,
  client_name   text not null,
  link_id       uuid not null references app_links (id) on delete cascade,
  app_name      text not null,
  tool          text not null check (length(tool) between 1 and 64),
  title         text,
  danger        text not null check (danger in ('routine', 'dangerous')),
  fingerprint   text not null check (length(fingerprint) = 43),
  args_sealed   bytea,                                   -- sealed with SecretBox, bound to id; wiped when the row ends
  preview       text,                                    -- what the app said it would do (relayed, unchecked)
  reason        text,                                    -- what the agent said (relayed, unchecked)
  -- A waiting request never expires: it stays until the person allows or denies it. An approved one must be used within 5 minutes (usable_until).
  state         text not null check (state in ('waiting', 'approved', 'used', 'done', 'failed', 'denied', 'expired', 'cancelled')),
  gone          boolean not null default false,          -- the agent stopped waiting; Allow still runs these values (the AI app's worker does it)
  stp           boolean not null default false,          -- the Allow used a fresh second factor (the statement then carries stp)
  values_taken  boolean not null default false,          -- the AI app's worker fetched the values of a "gone" request (once)
  result_code   text,
  notified      text,                                    -- push, held (quiet hours), none, dropped
  created_at    timestamptz not null default now(),
  decided_at    timestamptz,
  usable_until  timestamptz,
  used_at       timestamptz
);
create index tool_proposals_user on tool_proposals (user_id, created_at desc);
create unique index tool_proposals_open on tool_proposals (client_id, link_id, tool, fingerprint) where state in ('waiting', 'approved');
