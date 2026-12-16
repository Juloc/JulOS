-- The owner is told when a person asks to join an app (mode approval): app_requests.notified is set once the notice was sent. Requests that are already there are not announced again.
alter table app_requests add column notified boolean not null default false;
update app_requests set notified = true;
