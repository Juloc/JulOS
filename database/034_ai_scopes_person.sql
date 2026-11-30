-- Hub: ein Schluessel je App mit Rechten (scopes) und Zaehlung je Person (docs/AI-GATEWAY.md, "As built: scopes and X-AI-Person").
--   ai_apps.scopes   was der Schluessel der App darf: ai (die KI-API), notify und bindings (beide noch ohne Weg, sie lassen sich nur speichern). Jede vorhandene App bekommt ai,
--                    so aendert sich fuer sie nichts. Mindestens ein Recht.
--   ai_usage_person  nur Zaehler je Tag, App, Anbieter, Modell und Person. person ist die Kennung aus der Kopfzeile X-AI-Person (eine zufaellige Kennung der App, nie ein Name); sie
--                    steht nur hier, nie im Log, nie im Verlauf, nie beim Anbieter. Gebraucht fuer Grenzen je Person ueber alle Apps. Wird mit der App geloescht.
alter table ai_apps add column scopes text[] not null default array['ai']::text[]
  check (cardinality(scopes) > 0 and scopes <@ array['ai', 'notify', 'bindings']::text[]);

create table ai_usage_person (
  day         date not null,
  person      text not null check (person ~ '^[A-Za-z0-9_-]{22,64}$'),
  app_id      uuid not null references ai_apps (id) on delete cascade,
  provider    text not null,
  model       text not null,
  requests    integer not null default 0,
  tokens_in   bigint not null default 0,
  tokens_out  bigint not null default 0,
  primary key (day, person, app_id, provider, model)
);
create index ai_usage_person_day on ai_usage_person (person, day);
