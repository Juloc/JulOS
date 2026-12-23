-- The updates door (docs/UPDATES-DOOR.md): what JulOS keeps of the updates that wait, the jobs that run them and what was announced.
--   update_items      the ONE list of waiting updates, written by the worker of the quarter hour (docker app for the store apps and JulOS itself, the agents' links for the agents); a request only reads it (decision 21.12).
--                     id: 'app:<catalog id>', 'agent:<host id>' or 'julos'. kind app | agent | julos. host_id and user_id name the machine and its owner for an agent (the rows go with the machine); system: a system app, which the docker app
--                     does not update by a button yet (the door answers not_yet). state ready | running | done | put_back | failed; job_id the last job.
--   update_jobs       one run: remote_id is the job at the docker app (null for an agent), roles the agent roles that must come back with the new version (the job is written before the order goes out, so an app job without remote_id and an agent job without roles are not sent yet), steps the five fixed steps as JSON (key, state, lines, times), outcome the end (a fixed code), noticed whether the person was told of the end, page_url the page of JulOS that shows the job of the docker app and where the owner answers its question, asks whether it waits for that answer.
--   update_announced  the pairs item + version a person was told "available" for, so one version is announced once.
create table update_items (
  id            text        primary key check (char_length(id) between 1 and 80),
  kind          text        not null check (kind in ('app', 'agent', 'julos')),
  host_id       uuid        references hosts (id) on delete cascade,
  user_id       uuid        references users (id) on delete cascade,
  machine       text        not null check (char_length(machine) <= 200),
  app           text        check (app is null or char_length(app) <= 64),
  name          text        not null check (char_length(name) between 1 and 200),
  from_version  text        check (from_version is null or char_length(from_version) <= 64),
  to_version    text        not null check (char_length(to_version) between 1 and 64),
  security      boolean     not null default false,
  restart       boolean     not null default true,
  size          bigint      check (size is null or size >= 0),
  system        boolean     not null default false,
  state         text        not null default 'ready' check (state in ('ready', 'running', 'done', 'put_back', 'failed')),
  job_id        uuid,
  checked_at    timestamptz not null
);
create index update_items_user on update_items (user_id);

create table update_jobs (
  id          uuid        primary key,
  item_id     text        not null,
  kind        text        not null check (kind in ('app', 'agent', 'julos')),
  remote_id   text,
  host_id     uuid,
  user_id     uuid,
  name        text        not null,
  to_version  text        not null,
  from_version text,
  started_by  uuid        not null,
  state       text        not null default 'running' check (state in ('running', 'done', 'put_back', 'failed')),
  steps       text        not null default '[]',
  roles       text[]      not null default '{}',
  outcome     text,
  started_at  timestamptz not null,
  ended_at    timestamptz,
  noticed     boolean     not null default false,
  page_url    text,
  asks        boolean     not null default false
);
create index update_jobs_running on update_jobs (state) where state = 'running';

create table update_announced (
  item_id    text        not null,
  version    text        not null,
  announced  timestamptz not null,
  primary key (item_id, version)
);
