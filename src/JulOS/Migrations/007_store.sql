-- The store (docs/ON-BASE.md step 4, S4, decisions 37 to 40): what JulOS keeps about the installs it asked the docker app to make.
--   store_installs     one row per install, reinstall and uninstall the owner started at /store: which app, the address and how it is reached, the id of the job at the docker app and what that job last said (state, outcome, address,
--                      the question it waits on, the steps). The worker of the store reads the running ones every few seconds. No code and no key is ever here.
--   by_store           the link (and the install code behind it) was made by an install of THIS store, not by a person at the consent page or the owner's own code: only such a link may be replaced by a later install of the store
--                      (the connected app that the older S3 rows name in installed_by / issued_by stays for a store that is an app of its own).
create table store_installs (
  id            uuid primary key,
  kind          text not null check (kind in ('install', 'reinstall', 'uninstall')),
  app           text not null,
  label         text not null,
  host          text,
  origin        text,
  reach         text check (reach in ('home', 'internet')),
  protected     boolean not null default false,
  remote_id     text,
  state         text not null default 'running' check (state in ('running', 'done', 'failed')),
  outcome       text,
  address       text,
  address_state text,
  question      text,
  answer_href   text,
  steps         jsonb not null default '[]',
  warnings      text[] not null default '{}',
  started_by    uuid references users (id) on delete set null,
  started_at    timestamptz not null,
  polled_at     timestamptz,
  finished_at   timestamptz
);
create index store_installs_app on store_installs (app, started_at desc);
create index store_installs_running on store_installs (started_at) where state = 'running';

alter table app_links add column by_store boolean not null default false;
alter table app_install_codes add column by_store boolean not null default false;
