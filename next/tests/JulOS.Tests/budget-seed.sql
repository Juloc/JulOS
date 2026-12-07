-- Rows for the page budget test (PageBudgetTests): run once, as ONE statement, before the pages are asked, with the id of the test person as $1.
-- Made-up data only (SEC-06). Every list of the app should have 10 000 rows here, so a page that asks in a loop or draws everything is red.
-- The lists of the sign-in centre are small by nature: the apps are registered by hand and the signing keys are removed 30 days after their retirement, so the page of the centre is asked with 100 apps and 20 keys.
with apps as (
  insert into oidc_apps (name, client_id, secret_hash, redirect_uris, roles)
  select 'App number ' || g, md5('budget-app-' || g), 'seed-filler-hash-not-a-secret', array['https://app' || g || '.example.com/signin-callback'], array['admin', 'member'] from generate_series(1, 100) g
), keys as (
  insert into oidc_keys (kid, alg, public_key, private_sealed, created_at, retired_at)
  select 'budget-kid-' || g, 'ES256', '\x00'::bytea, null, now() - make_interval(days => g), now() - make_interval(days => g - 1) from generate_series(1, 20) g
)
select 1 where $1::uuid is not null;
