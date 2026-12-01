-- Hub, Teil (e): eine App durch einmaliges Anmelden verbinden (docs/SCOPE-HUB.md, docs/AI-GATEWAY.md). Neue Tabellen, nichts Vorhandenes wird veraendert.
--   app_links       eine Verbindung je Ursprung (Schema, Host, Port) der App: welcher Eintrag bei der KI (ai_apps) und welche App der Anmelde-Zentrale (oidc_apps) daraus entstanden sind.
--                   return_uri: die Rueckkehr-Adresse der letzten Verbindung (ein erneutes Verbinden mit anderem Pfad braucht den ausdruecklichen Haken). Faellt ein Eintrag weg, wird die Spalte leer (der Eintrag der anderen Seite bleibt). revoked_at: die Schluessel sind widerrufen (Entkoppeln, Wiederverwendung eines Codes).
--   app_link_codes  der Einmal-Code des Austauschs: nur als Hash, 60 Sekunden gueltig, genau einmal, gebunden an die Herausforderung (PKCE) und die Rueckkehr-Adresse. payload: die frisch
--                   erzeugten Schluessel, mit dem Geheimnis des Servers (SecretBox) verschluesselt, bis der Code eingeloest wird; danach geleert. Nie im Klartext in der Datenbank.
create table app_links (
  id           uuid primary key default gen_random_uuid(),
  origin       text not null,
  name         text not null,
  ai_app_id    uuid references ai_apps (id) on delete set null,
  oidc_app_id  uuid references oidc_apps (id) on delete set null,
  return_uri   text not null default '',
  linked_at    timestamptz not null default now(),
  revoked_at   timestamptz
);
create unique index app_links_origin on app_links (lower(origin));
create index app_links_ai on app_links (ai_app_id);

create table app_link_codes (
  hash         text primary key,
  link_id      uuid not null references app_links (id) on delete cascade,
  challenge    text not null,
  return_uri   text not null,
  hub_base     text not null,
  payload      bytea,
  created_at   timestamptz not null default now(),
  expires_at   timestamptz not null,
  used_at      timestamptz,
  delivered    boolean not null default false
);
create index app_link_codes_link on app_link_codes (link_id);
