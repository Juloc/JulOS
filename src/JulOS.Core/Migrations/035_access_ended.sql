-- "This person's access to the app ended" (the role was taken, the person was blocked or deleted): the entry of the queue says so and its logout token carries the claim access_ended, so the app ends
-- the person's sessions, keys and links, not only the sessions. Such an entry names no session (sid is empty): there is one per app and person.
alter table oidc_logouts add column access_ended boolean not null default false;
