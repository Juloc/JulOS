-- Several accounts on one browser (the base's decision 1156): the mark of the browser a logout token is owed to after an account left it, so the desk there keeps the app closed until the token arrived;
-- and the mark of the browser that asked for a code, so a new sign-in of an app there opens it again. The marks are no secret.
alter table oidc_codes add column browser text;
alter table oidc_grants add column browser text;          -- which browser asked for the code this grant came from: every way that queues its logout token marks it
alter table oidc_logouts add column browser text;
create index oidc_logouts_browser_idx on oidc_logouts (browser) where browser is not null;
