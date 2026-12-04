-- The limits of an app's entry in the AI app (it has no read call): a renewed entry (reconnect without the key kept) gets the old limits back when the consent did not set new ones.
alter table app_links add column remote_daily bigint, add column remote_monthly bigint;
