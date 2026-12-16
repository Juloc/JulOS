-- An install that already had people before the guided setup came (decision 136): it is never put into the guided setup (no banner, no first visit to /setup/steps). The mark is written once, here, only when
-- accounts exist at this moment; a new install runs this script before its first account, so it gets no mark and is guided as decision 135 says. The diagnose page tells what is still open.
insert into instance_settings (key, value) select 'setup.before_guided', 'true'::jsonb where exists (select 1 from users) on conflict (key) do nothing;
