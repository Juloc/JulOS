-- The history of the store says what a job did in a sentence ("Todo updated to 1.3.1"): the version a job brings and the one that ran before it. Both unknown for older rows.
alter table store_installs add column version text;
alter table store_installs add column was_version text;
