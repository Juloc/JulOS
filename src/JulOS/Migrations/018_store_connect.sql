-- The store links an app that runs in place (decision 118): a job of kind "connect" is a row of store_installs like an install, a reinstall and an uninstall.
--   rights   the rights the install code of the job carried (never the code itself): the job page shows what the app was given.
alter table store_installs drop constraint store_installs_kind_check;
alter table store_installs add constraint store_installs_kind_check check (kind in ('install', 'reinstall', 'uninstall', 'connect'));
alter table store_installs add column rights text[] not null default '{}';
