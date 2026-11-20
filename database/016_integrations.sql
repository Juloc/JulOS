-- Gemeinsame Integrationsschicht (docs/INTEGRATIONS.md, Meilenstein M0): Systeme im Heimnetz (zuerst Docker ueber einen Socket-Proxy), die JulOS ansieht
-- und spaeter in engen Grenzen steuert. Nur neue Tabellen, nichts Bestehendes aendert sich (rueckwaertskompatibel).
-- Eine Integration gehoert der Instanz (wie Caddy und DDNS), nicht einem Benutzer: created_by sagt nur, wer sie angelegt hat.
-- level ist die gespeicherte Stufe (off, read, control); die Obergrenze steht in der Umgebung des Servers (JULOS_INTEGRATIONS_MAX, JULOS_<ART>) und gilt immer darueber.
-- paused ist der Not-Aus: die wirksame Stufe ist dann off, ohne dass etwas geloescht wird.
create table integrations (
  id               uuid primary key default gen_random_uuid(),
  created_by       uuid references users (id) on delete set null,
  kind             text not null,
  name             text not null,
  icon             text not null default 'box',
  sort             integer not null default 0,
  base_url         text not null default '',
  level            text not null default 'off' check (level in ('off', 'read', 'control')),
  paused           boolean not null default false,
  secret_file      text not null default '',
  tls_pin          text not null default '',
  options          jsonb not null default '{}'::jsonb,
  interval_seconds integer not null default 30,
  timeout_seconds  integer not null default 5,
  max_body_kb      integer not null default 256,
  created_at       timestamptz not null default now()
);
create index integrations_kind_idx on integrations (kind, sort, created_at);

-- Zugangsdaten nur verschluesselt (SecretBox, die Id dieser Zeile ist "zugehoerige Daten"), nie in einer Antwort, nie im Log.
-- Zwei verschiedene Zugaenge, wo das Ziel es kann: read (Standard) und control (nur fuer eine bestaetigte Aktion entschluesselt).
create table integration_secrets (
  id             uuid primary key default gen_random_uuid(),
  integration_id uuid not null references integrations (id) on delete cascade,
  purpose        text not null check (purpose in ('read', 'control')),
  secret         bytea not null,
  unique (integration_id, purpose)
);

-- Verlauf: Aenderungen der Konfiguration, Stufenwechsel, Not-Aus und spaeter jede Schreibaktion (auch abgelehnte und fehlgeschlagene).
-- Nie ein Geheimnis, nie eine Antwort des Ziels; detail hoechstens 200 Zeichen. Es bleiben die letzten 1000 Zeilen.
create table integration_audit (
  id             bigserial primary key,
  at             timestamptz not null default now(),
  user_id        uuid,
  integration_id uuid,
  kind           text not null,
  action         text not null,
  target         text not null default '',
  trigger        text not null,
  ok             boolean not null,
  outcome        text not null default '',
  detail         text not null default ''
);
create index integration_audit_at_idx on integration_audit (at desc);
