-- CONTRACT-03: ein Code, der keinen Schluessel geschaffen hat (die App wollte den vorhandenen behalten), traegt kein Zeichen dafuer: eine zweite Vorlage widerruft dann nichts.
-- made_key: true, wenn der Austausch einen Schluessel erzeugt hat (bei JulOS oder in der KI-App); false, wenn beide behalten wurden.
alter table app_link_codes add column made_key boolean not null default true;
