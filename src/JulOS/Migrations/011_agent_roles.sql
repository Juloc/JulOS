-- Two agents per machine (decision 93, docs/PLAN-TWO-AGENTS.md): a machine has up to one agent per ROLE, "host" (the sandboxed system service: system values, updates, services, Docker, files as root) and "desktop" (the person's session: window bar,
-- programs, clipboard, photo, file). The key of an agent becomes (host_id, role); an enrolment code is made for one role and gives the token of that role only, so enrolling one role never touches the other one's token.
-- Agents that exist now are marked legacy (column "legacy"): the server, never the agent's hello, decides that the old fallback may apply to them. A new enrolment is never legacy.
-- An agent that exists already was ONE agent for both: when its last hello held the word "desktop", or its platform is not a "-host" one (the same rule as the import, AgentLabels.KindOf), it becomes role desktop (the server still sends it the host requests while the machine has no host agent of its own: AgentRoute), every other one becomes role host.
alter table agents add column role text not null default 'host' check (role in ('host', 'desktop'));
alter table agents add column legacy boolean not null default false;
update agents set legacy = true;
update agents set role = 'desktop' where 'desktop' = any (caps) or coalesce(platform, '') not like '%-host';
alter table agents drop constraint agents_pkey;
alter table agents add primary key (host_id, role);

alter table agent_codes add column role text not null default 'host' check (role in ('host', 'desktop'));
