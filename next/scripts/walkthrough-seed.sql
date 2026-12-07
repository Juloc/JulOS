-- Rows for the walkthrough (tools/walkthrough.sh): run once in its throwaway database, after the test account exists.
-- Made-up data only (SEC-06). Every list and table is walked with rows in it, one title long enough to wrap on a phone, and notes on some.
-- Three more people for the people pages: one active, one blocked, one invited who has no link any more (a link is a secret nobody can write into a file). Made-up names, no password and no key that anybody could use.
insert into users (id, name, password_hash, totp_secret, totp_confirmed, roles, state) values
  ('00000000-0000-7000-8000-0000000000a1', 'ines', '', '', true, array['member'], 'active'),
  ('00000000-0000-7000-8000-0000000000a2', 'noor', '', '', true, array['viewer'], 'blocked'),
  ('00000000-0000-7000-8000-0000000000a3', 'omar', '', '', false, array['member'], 'invited');

-- Two connected apps for the list of connected apps (CONTRACT-03; the page exists only when the start app runs with --connect-demo): one live, one taken back. Made-up names and addresses; the key hashes are filler no key hashes to.
insert into connected_apps (id, origin, name, return_uri, scopes, key_hash, linked_at, revoked_at) values
  ('00000000-0000-7000-8000-0000000000c1', 'https://calendar.example', 'Calendar', 'https://calendar.example/connect/return', array['demo.read'], 'seed-filler-hash-not-a-key-1', now() - interval '3 days', null),
  ('00000000-0000-7000-8000-0000000000c2', 'https://notes.example', 'Notes', 'https://notes.example/connect/return', array['demo.read'], null, now() - interval '9 days', now() - interval '2 days');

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
insert into oidc_keys (id, kid, alg, public_key, private_sealed, created_at, retired_at) values
  ('00000000-0000-7000-8000-0000000000f3', 'seed-kid-retired', 'ES256', '\x00', null, now() - interval '90 days', now() - interval '60 days'),
  ('00000000-0000-7000-8000-0000000000f4', 'seed-kid-active', 'ES256', '\x00', null, now() - interval '60 days', null);
