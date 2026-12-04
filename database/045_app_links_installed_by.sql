-- Install link: which app (the Docker app's key) made the last install of this link. A reinstall (replace) is allowed only for the same issuing app; any other existing link needs the owner.
-- A connect through the owner's page clears it again (AppLinkStore.SaveAsync).
alter table app_links add column installed_by uuid references ai_apps (id) on delete set null;
