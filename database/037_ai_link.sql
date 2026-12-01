-- Teil A4 (docs/AI-APP-PLAN.md): JulOS und die KI-App (ai) sind verbunden. Wird bei JulOS eine App mit KI verbunden und die KI-App ist verbunden, legt JulOS den Eintrag der App in der KI-App an.
--   app_links.ai_remote_id  der Eintrag der App in der KI-App (dort angelegt ueber /api/system/apps); leer: die KI laeuft ueber JulOS selbst. Beim Entkoppeln wird er dort entfernt.
--   ai_apps.scopes          darf jetzt auch leer sein: der Schluessel einer App, deren KI ueber die KI-App laeuft, traegt das Recht ai nicht mehr; er dient dem Entkoppeln (das braucht kein Recht).
alter table app_links add column ai_remote_id uuid;
alter table ai_apps drop constraint ai_apps_scopes_check;
alter table ai_apps add constraint ai_apps_scopes_check check (scopes <@ array['ai', 'signin', 'notify', 'bindings']::text[]);
