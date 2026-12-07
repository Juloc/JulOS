-- The list of machines ("Rechner") and the agent of each (step 6a, decisions 46 to 55). The same semantics as the old JulOS (database/006, 008, 011, 017): a host belongs to a person (at most 20, counted in the service),
-- an agent belongs to ONE host, its token stands only as a SHA-256 value, an enrolment code stands only as a SHA-256 value, lasts 10 minutes and is used once. What the old tables held for the machines' work
-- (connections, host logins, host actions) is NOT here: the apps that take over keep it in the vault. Every statement names the owner (DATA-03).
create table hosts (
  id          uuid primary key default gen_random_uuid(),
  user_id     uuid not null references users (id) on delete cascade,
  name        text not null check (char_length(name) between 1 and 60),
  hostname    text,                       -- what the agent says about itself (display values); kept when the agent goes
  os          text,
  created_at  timestamptz not null default now()
);
create index hosts_user_idx on hosts (user_id, created_at, id);

create table agents (
  host_id      uuid primary key references hosts (id) on delete cascade,
  user_id      uuid not null references users (id) on delete cascade,
  token_hash   text not null unique,
  created_at   timestamptz not null default now(),
  last_seen    timestamptz,
  version      text,
  platform     text,
  caps         text[] not null default '{}',     -- what the agent said in its last hello (known words only)
  allow        text[] not null default '{}',     -- the actions the agent allows locally (hello "allow")
  auto_update  boolean not null default false,
  control      text not null default 'read' check (control in ('read', 'updates', 'full'))    -- what the SERVER may order of this agent; read for the apps of step 6c
);
create index agents_user_idx on agents (user_id);

create table agent_codes (
  code_hash   text primary key,
  host_id     uuid not null references hosts (id) on delete cascade,
  user_id     uuid not null references users (id) on delete cascade,
  expires_at  timestamptz not null
);
create index agent_codes_host_idx on agent_codes (host_id);
