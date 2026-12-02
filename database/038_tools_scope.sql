-- Teil A5 (docs/AI-APP-PLAN.md): das Recht tools fuer Schluessel von Apps (die KI-App ruft damit das Werkzeug-Tor POST /api/tools/v1) und Zugaenge fuer KI-Agenten "ueber die KI-App".
--   ai_apps.scopes          darf auch tools tragen.
--   mcp_clients             ein Zugang kann jetzt zu einem App-Schluessel gehoeren (via_app_id) und hat dann keinen eigenen Schluessel (key_hash leer): er entsteht beim ersten Aufruf eines neuen
--                           X-Tool-Client (via_client: die Kennung des KI-Clients bei der KI-App). Wird der App-Eintrag geloescht, gehen seine Zugaenge mit.
--   ai_apps.owner_id        der Benutzer, dem die Zugaenge ueber die KI-App gehoeren (wer die App mit dem Recht tools verbunden oder bearbeitet hat).
alter table ai_apps add column owner_id uuid references users (id) on delete set null;
alter table ai_apps drop constraint ai_apps_scopes_check;
alter table ai_apps add constraint ai_apps_scopes_check check (scopes <@ array['ai', 'signin', 'notify', 'bindings', 'tools']::text[]);
alter table mcp_clients alter column key_hash drop not null;
alter table mcp_clients add column via_app_id uuid references ai_apps (id) on delete cascade;
alter table mcp_clients add column via_client text;
alter table mcp_clients add constraint mcp_clients_via_check check ((via_app_id is null) = (via_client is null) and ((via_app_id is null) = (key_hash is not null)));
create unique index mcp_clients_via on mcp_clients (via_app_id, via_client) where via_app_id is not null;
