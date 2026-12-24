-- How far a running job of the store is, of 100, when the docker app says it (else the store counts the phases).
alter table store_installs add column percent int;
