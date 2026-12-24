-- Why a job of the store failed, in the docker app's plain words (cleaned and cut by JulOS), so the history still says it when the docker app has forgotten the job.
alter table store_installs add column reason_de text;
alter table store_installs add column reason_en text;
