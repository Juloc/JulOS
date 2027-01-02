-- An app of the family always has its door for logout tokens at the same path. Apps that were registered by hand, or before the connect page asked for it, have no address here: nobody ever told them that a session ended, and on a browser with several accounts they
-- stayed closed for the next person for good (an entry without an address counts as not taken). The address follows from the address of their sign-in; one that was entered stays.
update oidc_apps a set backchannel_uri = (select replace(u, '/api/auth/hub/callback', '/api/auth/hub/backchannel-logout') from unnest(a.redirect_uris) with ordinality r(u, n) where u ~ '^https://[^/?#]+/api/auth/hub/callback$' order by n limit 1)
  where a.kind = 'base' and a.backchannel_uri is null and exists (select 1 from unnest(a.redirect_uris) u where u ~ '^https://[^/?#]+/api/auth/hub/callback$');

-- what was put aside because there was no address, and still keeps an app closed on a browser, is sent now
update oidc_logouts l set done_at = null, result = null, attempts = 0, next_at = now()
  from oidc_apps a where a.id = l.app_id and a.backchannel_uri is not null and l.browser is not null and l.result = 'no_uri';
