-- Zugang fuer KI-Agenten, Stufe 2 (docs/MCP-PHASE2.md): ein Agent darf eine vorhandene Aktion eines Hosts vorschlagen; der Besitzer erlaubt oder lehnt ab, erst dann laeuft sie.
--   mcp_proposals  die Vorschlaege. client_name und host_name bleiben stehen, auch wenn der Zugang oder der Host geloescht wird (client_id wird dann leer). reason ist Text des Agenten (hoechstens
--                  200 Zeichen) und wird dem Besitzer als solcher gezeigt. job: die Kennung des Auftrags im Aktionsdienst, sobald die Aktion laeuft. result_code: ok oder der Fehlercode der Aktion.
--                  Nie ein Inhalt der Ausgabe. Es bleiben die letzten 500 je Benutzer.
--   mcp_client_hosts.logs_free  der Zugang darf von diesem Host Logs lesen, ohne dass der Besitzer jedes Mal zustimmt (Vorgabe: aus).
create table mcp_proposals (
  id           uuid primary key default gen_random_uuid(),
  user_id      uuid not null references users (id) on delete cascade,
  client_id    uuid references mcp_clients (id) on delete set null,
  client_name  text not null,
  host_id      uuid not null references hosts (id) on delete cascade,
  host_name    text not null,
  action       text not null,
  target       text,
  target_name  text,
  lines        int,
  reason       text,
  state        text not null check (state in ('waiting', 'approved', 'denied', 'running', 'ok', 'failed', 'expired', 'cancelled')),
  job          text,
  result_code  text,
  created_at   timestamptz not null default now(),
  decided_at   timestamptz,
  expires_at   timestamptz not null
);
create index mcp_proposals_user on mcp_proposals (user_id, created_at desc);
create index mcp_proposals_client on mcp_proposals (client_id, state);

alter table mcp_client_hosts add column logs_free boolean not null default false;
