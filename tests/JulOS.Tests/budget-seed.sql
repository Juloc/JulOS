-- Rows for the page budget test (PageBudgetTests): run once, as ONE statement, before the pages are asked, with the id of the test person as $1.
-- Made-up data only (SEC-06). Every list of the app should have 10 000 rows here, so a page that asks in a loop or draws everything is red.
-- The lists of the AI approvals (step 4): the page of a list shows at most 50 open and 30 finished requests and 50 permissions for a chat, so these are asked with 10 000 rows each; the clients are at most 50 by rule.
-- The lists of the sign-in centre are small by nature: the apps are registered by hand and the signing keys are removed 30 days after their retirement, so the page of the centre is asked with 100 apps and 20 keys.
with apps as (
  insert into oidc_apps (name, client_id, secret_hash, redirect_uris, roles)
  select 'App number ' || g, md5('budget-app-' || g), 'seed-filler-hash-not-a-secret', array['https://app' || g || '.example.com/signin-callback'], array['admin', 'member'] from generate_series(1, 100) g
  returning id, name, client_id
), linked as (
  insert into connected_apps (id, origin, name, return_uri, scopes, key_hash, linked_at, client_id)
  select gen_random_uuid(), 'https://' || a.client_id || '.example.com', a.name, 'https://' || a.client_id || '.example.com/connect/back', array['tools'], md5('budget-key-' || a.client_id), now(), 'app-' || substr(a.client_id, 1, 8) from apps a
  returning id, origin, client_id
), link_rows as (
  insert into app_links (connected_app_id, oidc_app_id, app_id, origin) select l.id, a.id, l.client_id, l.origin from linked l join apps a on 'https://' || a.client_id || '.example.com' = l.origin
), clients as (
  insert into tool_clients (user_id, name, via_client, kind, trusted, auto) select $1, 'Client ' || g, 'budget-client-' || g, case when g % 2 = 0 then 'assistant' else 'agent' end, g % 5 = 0, g % 3 = 0 from generate_series(1, 50) g
  returning id, name
), first_app as (
  select id from apps where name = 'App number 1'
), levels as (
  insert into tool_client_apps (client_id, app_id, level) select c.id, f.id, 'propose' from clients c cross join first_app f
), proposals as (
  insert into tool_proposals (user_id, client_id, client_name, app_id, app_name, tool, title, danger, fingerprint, chat, state, created_at)
  select $1, (select id from clients where name = 'Client ' || (1 + g % 50)), 'Client ' || (1 + g % 50), f.id, 'App number 1', 'tool_' || g, 'Request number ' || g, case when g % 7 = 0 then 'dangerous' else 'routine' end,
         substr(md5(g::text) || md5(g::text || 'x'), 1, 43), 'chat' || g, case when g % 3 = 0 then 'waiting' else 'done' end, now() - make_interval(secs => g)
  from generate_series(1, 10000) g cross join first_app f
), grants as (
  insert into tool_chat_grants (user_id, client_id, app_id, chat, created_at, expires_at)
  select $1, (select id from clients where name = 'Client ' || (1 + g % 50)), f.id, 'chat' || g, now() - make_interval(mins => g % 600), now() - make_interval(mins => g % 600) + interval '24 hours'
  from generate_series(1, 10000) g cross join first_app f
), installs as (
  insert into store_installs (id, kind, app, label, host, origin, reach, remote_id, state, outcome, steps, started_at, polled_at, finished_at)
  select gen_random_uuid(), 'install', 'app-' || g, 'App ' || g, 'app-' || g || '.example.com', 'https://app-' || g || '.example.com', 'home', 'job-' || g, 'done', 'ok', '[{"name":"image","state":2}]', now() - make_interval(hours => g), now(), now()
  from generate_series(1, 30) g
), keys as (
  insert into oidc_keys (kid, alg, public_key, private_sealed, created_at, retired_at)
  select 'budget-kid-' || g, 'ES256', '\x00'::bytea, null, now() - make_interval(days => g), now() - make_interval(days => g - 1) from generate_series(1, 20) g
), machines as (
  insert into hosts (id, user_id, name, hostname, os)
  select ('00000000-0000-7000-8000-0000000b00' || lpad(g::text, 2, '0'))::uuid, $1, 'Machine ' || g, 'machine-' || g || '.example.com', 'Debian 13'
  from generate_series(1, 20) g
  returning id
), machine_agents as (
  insert into agents (host_id, user_id, token_hash, last_seen, version, platform, caps)
  select id, $1, md5('budget-agent-' || id::text) || md5(id::text), now() - interval '1 minute', '0.7.1', 'linux', array['desktop', 'host']
  from machines

)
select 1 where $1::uuid is not null;
