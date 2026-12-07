-- Every connect, reconnect and reinstall of an app is a new generation of its link. An install code remembers the generation it made,
-- so shown again later it revokes only that connection and never a newer one (docs/SCOPE-HUB.md 5.2, CONTRACT-03).
alter table app_links add column generation bigint not null default 1;
alter table app_install_codes add column link_generation bigint;
