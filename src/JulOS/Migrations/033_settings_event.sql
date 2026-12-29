-- "Set once in JulOS, valid everywhere" (decision 165): when one of a person's five settings changes, every app of the family the person is signed in to is to be told, over the queue of the logout tokens (reason 'settings', no sid).
-- A trigger, so no way of saving can forget it and saving waits for nothing: the worker sends the values as they are at the moment it sends. One entry waits per app and person; a new change replaces it, also one that is being sent just now.
create function julos_settings_changed() returns trigger language plpgsql as $$
declare
  changed record;
begin
  if tg_op = 'DELETE' then changed := old; else changed := new; end if;
  if changed.key not in ('lang', 'scheme', 'accent', 'density', 'zone') then return null; end if;
  delete from oidc_logouts l using oidc_grants g
    where g.user_id = changed.user_id and l.app_id = g.app_id and l.sub = g.sub and l.reason = 'settings' and l.done_at is null;
  insert into oidc_logouts (app_id, sub, user_name, sid, reason, next_at)
    select distinct on (g.app_id) g.app_id, g.sub, g.user_name, '', 'settings', to_timestamp(0)
    from oidc_grants g join oidc_apps a on a.id = g.app_id
    where g.user_id = changed.user_id and a.kind = 'base' and a.enabled and a.backchannel_uri is not null;
  return null;
end $$;

create trigger julos_settings_added after insert or delete on user_settings for each row execute function julos_settings_changed();
create trigger julos_settings_saved after update on user_settings for each row when (old.value is distinct from new.value) execute function julos_settings_changed();

-- once for everybody: what people set in JulOS before this reaches the apps they are signed in to now, not only after the next change. An app that does not know the event yet refuses it; it hears the values at the next sign-in or change.
insert into oidc_logouts (app_id, sub, user_name, sid, reason, next_at)
  select distinct on (g.app_id, g.sub) g.app_id, g.sub, g.user_name, '', 'settings', to_timestamp(0)
  from oidc_grants g join oidc_apps a on a.id = g.app_id
  where a.kind = 'base' and a.enabled and a.backchannel_uri is not null
    and exists (select 1 from user_settings s where s.user_id = g.user_id and s.key in ('lang', 'scheme', 'accent', 'density', 'zone'));
