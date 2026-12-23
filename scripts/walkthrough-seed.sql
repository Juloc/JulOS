-- Rows for the walkthrough (tools/walkthrough.sh): run once in its throwaway database, after the test account exists.
-- Made-up data only (SEC-06). Every list and table is walked with rows in it, one title long enough to wrap on a phone, and notes on some.
-- Three more people for the people pages: one active, one blocked, one invited who has no link any more (a link is a secret nobody can write into a file). Made-up names, no password and no key that anybody could use.
insert into users (id, name, password_hash, totp_secret, totp_confirmed, roles, state) values
  ('00000000-0000-7000-8000-0000000000a1', 'ines', '', '', true, array['member'], 'active'),
  ('00000000-0000-7000-8000-0000000000a2', 'noor', '', '', true, array['viewer'], 'blocked'),
  ('00000000-0000-7000-8000-0000000000a3', 'omar', '', '', false, array['member'], 'invited');

-- Two connected apps for the list of connected apps (CONTRACT-03; the page exists only when the start app runs with --connect-demo): one live, one taken back. Made-up names and addresses; the key hashes are filler no key hashes to.
insert into connected_apps (id, origin, name, return_uri, scopes, key_hash, linked_at, revoked_at, client_id) values
  ('00000000-0000-7000-8000-0000000000c1', 'https://calendar.example', 'Calendar', 'https://calendar.example/connect/return', array['demo.read', 'tools'], 'seed-filler-hash-not-a-key-1', now() - interval '3 days', null, 'calendar'),
  ('00000000-0000-7000-8000-0000000000c2', 'https://notes.example', 'Notes', 'https://notes.example/connect/return', array['demo.read'], null, now() - interval '9 days', now() - interval '2 days', null);

-- What this app is connected to (CONTRACT-03, the asking half; the page /settings/connect): the hub (with the sign-in client and the AI connection its connect made) and another app. Made-up names and addresses; no key (the hub's key is the hub's setting).
insert into app_connections (id, origin, kind, name, base_url, key_sealed, scopes, app_id, signin_issuer, ai_base, linked_at) values
  ('00000000-0000-7000-8000-0000000000d1', 'https://hub.example', 'hub', 'hub.example', 'https://hub.example', null, array['ai', 'signin'], 'app-seed-1', 'https://hub.example', 'https://ai.example', now() - interval '2 days'),
  ('00000000-0000-7000-8000-0000000000d2', 'https://notes.example', 'app', 'notes.example', 'https://notes.example', null, array['notes.read'], 'app-seed-2', null, null, now() - interval '5 hours');

-- Four access tokens for the page of the tokens (1.3): a live one with all rights that was used, a live read-only one made by the administrator for another person, one that has ended, one that was taken back. Made-up names; the hashes are filler no token hashes to.
insert into access_tokens (id, user_id, name, hash, read_only, created_at, created_by, expires_at, last_used_at, revoked_at)
select t.id::uuid, coalesce(t.person_id, u.id), t.name, 'seed-filler-hash-not-a-token-' || t.n, t.read_only, now() - interval '20 days', u.id, now() + t.ends, t.used, t.revoked
from (values
  (1, '00000000-0000-7000-8000-0000000000e1', null::uuid, 'Claude on the laptop, with a name long enough to wrap on a phone', false, interval '70 days', now() - interval '3 hours', null::timestamptz),
  (2, '00000000-0000-7000-8000-0000000000e2', '00000000-0000-7000-8000-0000000000a1'::uuid, 'Reading list sync', true, interval '160 days', null::timestamptz, null::timestamptz),
  (3, '00000000-0000-7000-8000-0000000000e3', null::uuid, 'Old script', false, interval '-2 days', now() - interval '12 days', null::timestamptz),
  (4, '00000000-0000-7000-8000-0000000000e4', null::uuid, 'Test token', true, interval '30 days', null::timestamptz, now() - interval '1 day')
) as t(n, id, person_id, name, read_only, ends, used, revoked)
cross join (select id from users order by created_at limit 1) as u;

-- One registered app of the sign-in centre (step 3b), with exactly one address for after the sign-out so the page "signed out" shows its link back. Made-up name and addresses; the secret hash is filler no secret hashes to.
insert into oidc_apps (id, name, client_id, secret_hash, redirect_uris, post_logout_uris, backchannel_uri, roles, enabled) values
  ('00000000-0000-7000-8000-0000000000f1', 'Calendar', '00000000000000000000000000000f01', 'seed-filler-hash-not-a-secret', array['https://calendar.example/signin-callback'], array['https://calendar.example/signed-out'], 'https://calendar.example/backchannel-logout', array['user', 'admin'], true);

-- The administration of the sign-in centre (step 3c): the address of the centre, a second app that is blocked and has a name long enough to wrap, a role of a person in the first app, and two signing keys (one active, one retired).
-- The made-up keys are filler no token was ever signed with (no private part).
insert into instance_settings (key, value) values ('oidc.issuer', to_jsonb('https://julos.example'::text)) on conflict (key) do nothing;
insert into oidc_apps (id, name, client_id, secret_hash, redirect_uris, post_logout_uris, backchannel_uri, roles, enabled, created_at, secret_changed_at) values
  ('00000000-0000-7000-8000-0000000000f2', 'Family notes with a name long enough to wrap on a phone', '00000000000000000000000000000f02', 'seed-filler-hash-not-a-secret-2',
   array['https://notes.example/signin-callback', 'http://localhost:5000/signin-callback'], '{}', null, array['reader', 'writer', 'admin'], false, now() - interval '40 days', now() - interval '12 days');
insert into oidc_roles (app_id, user_id, role) values ('00000000-0000-7000-8000-0000000000f1', '00000000-0000-7000-8000-0000000000a1', 'user');
-- the live Calendar is linked to the app Calendar of the centre with the right tools: this is how the AI app reaches it (decision 32)
insert into app_links (connected_app_id, oidc_app_id, app_id, origin, linked_at) values ('00000000-0000-7000-8000-0000000000c1', '00000000-0000-7000-8000-0000000000f1', 'calendar', 'https://calendar.example', now() - interval '3 days');
-- the public parts of two throwaway P-256 keys (their private parts were never kept), so the key set reads them as keys
insert into oidc_keys (id, kid, alg, public_key, private_sealed, created_at, retired_at) values
  ('00000000-0000-7000-8000-0000000000f3', 'seed-kid-retired', 'ES256', '\x3059301306072a8648ce3d020106082a8648ce3d03010703420004834a249f5f1373d81881bf932b47d0b18beaf80ece3e3aa3271590edfe6d3ec25b3efe58b2def2aa2a84e2ba62d840212d59a9ee1d4ea02c3fb53aaa02faf049', null, now() - interval '90 days', now() - interval '60 days'),
  ('00000000-0000-7000-8000-0000000000f4', 'seed-kid-active', 'ES256', '\x3059301306072a8648ce3d020106082a8648ce3d03010703420004ccf23ee74b7a8177425f9d464ca805ffff7d04a3b58b76359fc55f092d1ea9bf5e4ea9491147f8e4ff496f64cf5927cf28f0012d98b201f7ba5e5e266cbde41a', null, now() - interval '60 days', null);

-- The AI approvals (step 4): the app Calendar is reachable for the AI app, two clients of the owner (an assistant at level "propose", an agent that may read), a waiting normal request that carries a chat, a waiting dangerous one, a finished one and a denied one, and permissions for a chat
-- (one running, one that ended). The made-up fingerprints are filler (no value is sealed: the sheet then shows no values). Made-up names and addresses (SEC-06).
insert into instance_settings (key, value) values ('tools.ai_origin', to_jsonb('https://ai.example.com'::text)) on conflict (key) do nothing;
insert into tool_clients (id, user_id, name, via_client, kind, trusted, created_at, last_used_at)
select t.id::uuid, u.id, t.name, t.via, t.kind, false, now() - interval '5 days', now() - interval '2 hours'
from (values
  ('00000000-0000-7000-8000-000000000101', 'Assistant in the browser, with a name long enough to wrap on a phone', 'seed-client-1', 'assistant'),
  ('00000000-0000-7000-8000-000000000102', 'Reading agent', 'seed-client-2', 'agent')
) as t(id, name, via, kind) cross join (select id from users order by created_at limit 1) as u;
insert into tool_client_apps (client_id, app_id, level) values
  ('00000000-0000-7000-8000-000000000101', '00000000-0000-7000-8000-0000000000f1', 'propose'),
  ('00000000-0000-7000-8000-000000000102', '00000000-0000-7000-8000-0000000000f1', 'read');
-- a third client with the automatic mode on (decision 138): no row of its own, so the page shows propose in every app it can reach
insert into tool_clients (id, user_id, name, via_client, kind, trusted, auto, created_at, last_used_at)
select '00000000-0000-7000-8000-000000000103'::uuid, u.id, 'Agent with automatic on', 'seed-client-3', 'agent', false, true, now() - interval '3 days', now() - interval '1 hour'
from (select id from users order by created_at limit 1) as u;
insert into tool_proposals (id, user_id, client_id, client_name, app_id, app_name, tool, title, danger, fingerprint, preview, reason, chat, state, created_at, decided_at)
select t.id::uuid, u.id, t.client::uuid, t.cname, '00000000-0000-7000-8000-0000000000f1', 'Calendar', t.tool, t.title, t.danger, t.fp, t.preview, t.reason, t.chat, t.state, now() - t.ago, case when t.state in ('done', 'denied') then now() - t.ago + interval '1 minute' end
from (values
  ('00000000-0000-7000-8000-000000000111', '00000000-0000-7000-8000-000000000101', 'Assistant in the browser, with a name long enough to wrap on a phone', 'add_event', 'Add a dentist visit on Friday at 10:00', 'routine', 'AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA', 'Adds one event to the calendar "Home".', 'You asked for a reminder of the dentist.', 'chatseed01', 'waiting', interval '5 minutes'),
  ('00000000-0000-7000-8000-000000000112', '00000000-0000-7000-8000-000000000101', 'Assistant in the browser, with a name long enough to wrap on a phone', 'delete_calendar', 'Delete the calendar "Old"', 'dangerous', 'BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB', 'Deletes the calendar "Old" and its 14 events.', null, 'chatseed01', 'waiting', interval '9 minutes'),
  ('00000000-0000-7000-8000-000000000113', '00000000-0000-7000-8000-000000000101', 'Assistant in the browser, with a name long enough to wrap on a phone', 'add_event', 'Add a lunch on Monday', 'routine', 'CCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCC', null, null, 'chatseed00', 'done', interval '3 hours'),
  ('00000000-0000-7000-8000-000000000114', '00000000-0000-7000-8000-000000000102', 'Reading agent', 'add_event', 'Add a meeting', 'routine', 'DDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDD', null, null, null, 'denied', interval '1 day')
) as t(id, client, cname, tool, title, danger, fp, preview, reason, chat, state, ago) cross join (select id from users order by created_at limit 1) as u;
insert into tool_chat_grants (id, user_id, client_id, app_id, chat, created_at, expires_at, ended_at, ended_by, uses, last_used_at)
select t.id::uuid, u.id, '00000000-0000-7000-8000-000000000101', '00000000-0000-7000-8000-0000000000f1', t.chat, now() - t.began, now() - t.began + interval '24 hours', t.ended, t.by, t.uses, now() - interval '20 minutes'
from (values
  ('00000000-0000-7000-8000-000000000121', 'chatseed00', interval '3 hours', null::timestamptz, null::text, 4),
  ('00000000-0000-7000-8000-000000000122', 'chatseed-old', interval '30 hours', now() - interval '7 hours', 'person', 2)
) as t(id, chat, began, ended, by, uses) cross join (select id from users order by created_at limit 1) as u;

-- How people come into an app (steps 3d and 3e): a person with no role who asked for access to Calendar (its mode is approval, with the link to register on its page), Family notes lets anybody register with a default role, and an
-- invitation that is for an app (the person has not finished it, so the row waits). Made-up names; no password and no key.
insert into users (id, name, password_hash, totp_secret, totp_confirmed, roles, state) values
  ('00000000-0000-7000-8000-0000000000a4', 'pia', '', '', true, array['member'], 'active'),
  ('00000000-0000-7000-8000-0000000000a5', 'quinn', '', '', false, array['member'], 'invited');
update oidc_apps set registration = 'approval' where id = '00000000-0000-7000-8000-0000000000f1';
update oidc_apps set registration = 'open', default_role = 'reader' where id = '00000000-0000-7000-8000-0000000000f2';
insert into app_requests (user_id, app_id, created_at) values ('00000000-0000-7000-8000-0000000000a4', '00000000-0000-7000-8000-0000000000f1', now() - interval '2 hours');
insert into app_invites (user_id, app_id, role) values ('00000000-0000-7000-8000-0000000000a5', '00000000-0000-7000-8000-0000000000f1', 'user');
insert into instance_settings (key, value) values ('people.registration', to_jsonb('open'::text)) on conflict (key) do update set value = excluded.value;

-- the store (step 4, S4): one install that waits on a question and one that is done (docker-app is not connected in the walkthrough, so its pages show the way to connect it)
insert into store_installs (id, kind, app, label, host, origin, reach, remote_id, state, outcome, question, answer_href, steps, started_at, polled_at) values
  ('00000000-0000-7000-8000-0000000000e1', 'install', 'todo', 'Todo', 'todo.example.com', 'https://todo.example.com', 'home', 'job-1', 'running', null, 'Which database server?', '/installs/job-1/answer',
   '[{"name":"image","state":2},{"name":"database","state":1},{"name":"proxy","state":0}]', now() - interval '3 minutes', now() - interval '3 seconds'),
  ('00000000-0000-7000-8000-0000000000e2', 'install', 'calendar', 'Calendar', 'cal.example.com', 'https://cal.example.com', 'internet', 'job-2', 'done', 'ok', null, null,
   '[{"name":"image","state":2},{"name":"proxy","state":2}]', now() - interval '2 days', now() - interval '2 days');

-- the machines (step 6a): one with a connected-looking agent that is out of date, one with an agent that was never seen, one bare machine
insert into hosts (id, user_id, name, hostname, os)
select t.id::uuid, u.id, t.name, t.hostname, t.os from (values
  ('00000000-0000-7000-8000-0000000000b1', 'Server in the cellar with a long name to wrap', 'cellar.example.com', 'Debian 13'),
  ('00000000-0000-7000-8000-0000000000b2', 'Laptop', 'laptop.example.com', 'Windows 11'),
  ('00000000-0000-7000-8000-0000000000b3', 'Spare', null, null),
  ('00000000-0000-7000-8000-0000000000b4', 'Workstation', 'workstation.example.com', 'Debian 13')
) as t(id, name, hostname, os) cross join (select id from users order by created_at limit 1) as u;
insert into agents (host_id, user_id, token_hash, last_seen, version, platform, caps, allow, auto_update)
select t.id::uuid, u.id, t.hash, now() - interval '2 minutes', t.version, t.platform, t.caps, array['updates'], t.auto from (values
  ('00000000-0000-7000-8000-0000000000b1', 'walkthrough-hash-1', '0.5.0', 'linux', array['desktop', 'host', 'sysinfo'], true),
  ('00000000-0000-7000-8000-0000000000b2', 'walkthrough-hash-2', '0.7.1', 'windows', array['desktop'], false)
) as t(id, hash, version, platform, caps, auto) cross join (select id from users order by created_at limit 1) as u;
update agents set role = 'desktop' where token_hash = 'walkthrough-hash-2';
-- a machine with two agents (decision 93): the system service and the session of the desktop
insert into agents (host_id, user_id, token_hash, last_seen, version, platform, caps, allow, auto_update, role)
select '00000000-0000-7000-8000-0000000000b4'::uuid, u.id, t.hash, now() - interval '1 minute', '0.14.0', t.platform, t.caps, t.allow, false, t.role from (values
  ('walkthrough-hash-3', 'linux-host', array['host', 'sysinfo', 'updates', 'services'], array['updates'], 'host'),
  ('walkthrough-hash-4', 'linux-x11', array['desktop'], array[]::text[], 'desktop')
) as t(hash, platform, caps, allow, role) cross join (select id from users order by created_at limit 1) as u;

-- The diagnose page (/settings/diagnose): links of the apps (a live one, a third live one, one taken back), the status of the backup and four groups of errors (new, rare, fixed, and one with a long title). Made-up names, addresses and frames (SEC-06).
insert into connected_apps (id, origin, name, return_uri, scopes, key_hash, linked_at, revoked_at, client_id) values
  ('00000000-0000-7000-8000-0000000000c3', 'https://finance.example', 'Finances with a name long enough to wrap on a phone', 'https://finance.example/connect/return', array['report'], 'seed-filler-hash-not-a-key-3', now() - interval '12 days', null, null);
insert into app_links (connected_app_id, app_id, origin, linked_at) values          -- the live Calendar is linked above
  ('00000000-0000-7000-8000-0000000000c2', 'notes', 'https://notes.example', now() - interval '9 days'),
  ('00000000-0000-7000-8000-0000000000c3', 'finance', 'https://finance.example', now() - interval '12 days');
insert into backup_status (id, last_at, last_file, last_bytes, last_ok, restore_at, restore_ok, restore_rows)
values (true, now() - interval '5 hours', 'julos-seed.dump', 2567890123, true, now() - interval '12 days', true, 4200)
on conflict (id) do update set last_at = excluded.last_at, last_file = excluded.last_file, last_bytes = excluded.last_bytes, last_ok = excluded.last_ok, restore_at = excluded.restore_at, restore_ok = excluded.restore_ok, restore_rows = excluded.restore_rows;
insert into app_errors (app_id, fingerprint, kind, type, path, status, source, frames, app_version, base_version, first_seen, last_seen, count) values
  ('00000000-0000-7000-8000-0000000000c1', '0123456789abcdef', 'exception', 'System.TimeoutException: connecting took too long for a type name that wraps on a phone', '/events', null, 'EventsPage', array['Calendar.Events.Load:12', 'Calendar.Pages.EventsPage.Define:40'], '1.1.0', '2.0.1-dev.52', now() - interval '2 days', now() - interval '2 hours', 14),
  ('00000000-0000-7000-8000-0000000000c3', '1123456789abcdef', 'status', 'HttpStatus', '/accounts/refresh', 502, null, '{}', '1.4.2', '2.0.1-dev.52', now() - interval '1 day', now() - interval '20 hours', 3),
  ('00000000-0000-7000-8000-0000000000c3', '2123456789abcdef', 'exception', 'System.FormatException', '/budget', null, 'BudgetPage', array['Finance.Budget.Parse:88'], '1.4.1', '2.0.1-dev.50', now() - interval '8 days', now() - interval '6 days', 1);

-- Google (decisions 145 and 146): two live links hold the right google, so the settings page lists them and "Google ganz trennen" asks them (their addresses answer nothing: not reached); the person has the id the apps know them by
update connected_apps set scopes = array_append(scopes, 'google') where id in ('00000000-0000-7000-8000-0000000000c1', '00000000-0000-7000-8000-0000000000c3');
insert into person_sub (user_id) select id from users order by created_at limit 1 on conflict do nothing;

-- The people app (/persons): a third app with several roles and a picture of the family's set, one more role of ines, and a signed-in device of hers (the hash is filler no cookie hashes to).
insert into oidc_apps (id, name, client_id, secret_hash, redirect_uris, post_logout_uris, roles, enabled) values
  ('00000000-0000-7000-8000-0000000000f5', 'To-Do', '00000000000000000000000000000f05', 'seed-filler-hash-not-a-secret-5', array['https://todo.example.com/signin-callback'], '{}', array['member'], true);
insert into oidc_roles (app_id, user_id, role) values ('00000000-0000-7000-8000-0000000000f5', '00000000-0000-7000-8000-0000000000a1', 'member');
insert into sessions (hash, user_id, created_at, last_seen, rotated_at, user_agent, ip, form_token) values
  ('seed-filler-session-hash-1', '00000000-0000-7000-8000-0000000000a1', now() - interval '2 days', now() - interval '2 hours', now() - interval '2 days',
   'Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X) AppleWebKit/605.1.15 Version/18.0 Mobile/15E148 Safari/604.1', '192.168.1.20', 'seed-filler-form-token-1'),
  ('seed-filler-session-hash-2', '00000000-0000-7000-8000-0000000000a4', now() - interval '6 days', now() - interval '1 day', now() - interval '6 days',
   'Mozilla/5.0 (Windows NT 10.0; Win64; x64) Gecko/20100101 Firefox/128.0', '192.0.2.7', 'seed-filler-form-token-2'),
  ('seed-filler-session-hash-3', '00000000-0000-7000-8000-0000000000a4', now() - interval '6 days', now() - interval '2 days', now() - interval '6 days',
   'Mozilla/5.0 (X11; Linux x86_64) Chrome/130.0 Safari/537.36', '192.0.2.8', 'seed-filler-form-token-3');
