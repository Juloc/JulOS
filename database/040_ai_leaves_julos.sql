-- Teil A6 (docs/AI-APP-PLAN.md): JulOS laesst los. Die KI (Anbieter, Budgets, Verbrauch, die API fuer Apps) und die Zugaenge fuer KI-Agenten mit eigenen Schluesseln leben seit Teil A1 bis A5 in der KI-App (ai).
-- Es gibt keine echten Daten in diesen Tabellen: das Tor war bei JulOS nie scharf geschaltet (nichts zum Mitnehmen; der Besitzer traegt Schluessel und Codex-Anmeldung in der KI-App selbst ein).
--   ai_providers, ai_usage, ai_usage_person  fallen weg (Anbieter und ihre Schluessel, der Verbrauch je Tag/App und je Person).
--   instance_settings                        die Schluessel ai.enabled, ai.defaultModel, ai.codexConfirmed, ai.codexSelfTest, ai.personDayTokens, ai.personMonthTokens fallen weg (ai.link und ai.link.pending, die
--                                            Verbindung zur KI-App, bleiben).
--   mcp_clients                              Zugaenge mit eigenem Schluessel (via_app_id leer) fallen weg, samt ihren Hosts (mcp_client_hosts, on delete cascade) und geteilten Terminals (nur im
--                                            Speicher; sie enden mit dem naechsten Pruefen). Es bleiben die Zugaenge "ueber die KI-App" (via_app_id gesetzt): ihre Stufen je Host, ihr Verlauf. Die Spalten
--                                            key_hash, key_hint und expires_at gibt es nur fuer eigene Schluessel; ohne sie ist via_app_id/via_client Pflicht. mcp_audit bleibt (Verlauf, nie ein Inhalt).
--   ai_apps                                  bleibt als die Schluessel der verbundenen Apps (Name aus der alten Zeit): ohne die Spalten der KI (allowed, Budgets, Rate, Bilder); das Recht "ai" gibt es
--                                            nicht mehr (die KI einer App laeuft ueber die KI-App, app_links.ai_remote_id). Ein Eintrag, der nur zum Tor gehoerte (nur "ai", keine Verbindung), hat keine Aufgabe
--                                            mehr und faellt weg; jeder andere behaelt seine uebrigen Rechte (auch leer: er dient dann nur dem Trennen).

drop table if exists ai_usage_person;
drop table if exists ai_usage;
drop table if exists ai_providers;

delete from instance_settings where key in ('ai.enabled', 'ai.defaultModel', 'ai.codexConfirmed', 'ai.codexSelfTest', 'ai.personDayTokens', 'ai.personMonthTokens');

delete from mcp_clients where via_app_id is null;
alter table mcp_clients drop constraint mcp_clients_via_check;
alter table mcp_clients alter column via_app_id set not null;
alter table mcp_clients alter column via_client set not null;
alter table mcp_clients drop column key_hash;
alter table mcp_clients drop column key_hint;
alter table mcp_clients drop column expires_at;

delete from ai_apps a where a.scopes <@ array['ai']::text[] and not exists (select 1 from app_links l where l.ai_app_id = a.id);
update ai_apps set scopes = array_remove(scopes, 'ai');
alter table ai_apps drop constraint ai_apps_scopes_check;
alter table ai_apps add constraint ai_apps_scopes_check check (scopes <@ array['signin', 'notify', 'bindings', 'tools']::text[]);
alter table ai_apps alter column scopes set default '{}';
alter table ai_apps drop column allowed;
alter table ai_apps drop column daily_tokens;
alter table ai_apps drop column monthly_tokens;
alter table ai_apps drop column rate_per_minute;
alter table ai_apps drop column allow_files;
