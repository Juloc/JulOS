-- Zugang fuer KI-Agenten (docs/MCP.md, Stufe 1: nur Lesen). Neue Tabellen, nichts Vorhandenes wird veraendert. (028 liegt auf einem anderen Zweig.)
--   mcp_clients       die Zugaenge (z. B. Claude Code auf einer Entwicklungsmaschine). key_hash: SHA-256 des Schluessels (der Schluessel selbst wird nur einmal angezeigt und nie gespeichert),
--                     key_hint: die letzten vier Zeichen zum Wiedererkennen. user_id: wessen Hosts der Zugang sehen kann. expires_at: leer = ohne Enddatum.
--   mcp_client_hosts  welche Hosts ein Zugang sehen darf und mit welcher Stufe. "none" ist keine Zeile. Erlaubt sind schon die spaeteren Stufen (propose, command), die Stufe 1 weder
--                     anbietet noch beachtet: dort gilt nur "read".
--   mcp_audit         jeder Aufruf eines Zugangs: Name, Werkzeug, Host, Ergebnis als kurzer Code, nie ein Inhalt. Eigene Tabelle, damit ein Agent mit vielen Aufrufen den
--                     Sicherheitsverlauf (security_audit, nur die letzten 500) nicht verdraengen kann. user_id: wem der Verlauf gehoert (jeder sieht nur seinen eigenen; die Grenze
--                     von 2000 Zeilen gilt je Benutzer). Kein Fremdschluessel auf den Zugang: ein geloeschter Zugang bleibt im Verlauf sichtbar. Fremdschluessel auf den Benutzer mit
--                     on delete cascade: wird der Benutzer geloescht, gehen auch seine Zeilen, sonst blieben sie fuer immer liegen (niemand sieht sie, kein Aufraeumen erreicht sie).
-- Der Schalter (an oder aus, aus ist der Anfang) steht in instance_settings (mcp.enabled).
create table mcp_clients (
  id            uuid primary key default gen_random_uuid(),
  user_id       uuid not null references users (id) on delete cascade,
  name          text not null,
  key_hash      bytea not null unique,
  key_hint      text not null,
  active        boolean not null default true,
  expires_at    timestamptz,
  created_at    timestamptz not null default now(),
  last_used_at  timestamptz
);
-- Der Name ist je Benutzer eindeutig, nicht ueber alle: sonst liesse sich an "name_taken" erraten, wie fremde Zugaenge heissen.
create unique index mcp_clients_name on mcp_clients (user_id, lower(name));

create table mcp_client_hosts (
  client_id  uuid not null references mcp_clients (id) on delete cascade,
  host_id    uuid not null references hosts (id) on delete cascade,
  level      text not null check (level in ('read', 'propose', 'command')),
  primary key (client_id, host_id)
);
create index mcp_client_hosts_host on mcp_client_hosts (host_id);

create table mcp_audit (
  id           bigserial primary key,
  user_id      uuid not null references users (id) on delete cascade,
  at           timestamptz not null default now(),
  client_name  text not null,
  tool         text not null,
  host         text,
  result       text not null
);
create index mcp_audit_user on mcp_audit (user_id, id desc);
