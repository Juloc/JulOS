-- An uninstall that leaves data behind ends with the outcome data_left and names what stayed (docker app 0.2.1-dev.15, decision 119).
--   kept   what is left of the app, as the docker app lists it: plain texts (at most 20 of at most 100 characters, cut when the row is written), shown as text on the job page, never as markup.
alter table store_installs add column kept text[] not null default '{}';
