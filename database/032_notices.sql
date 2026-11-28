-- Mitteilungen (docs/SHELL-UMBAU.md, Punkt 17): die Meldungen des Servers stehen auch in der Liste hinter der Glocke.
--   seen_at  die Person hat die Liste geoeffnet, waehrend der Eintrag darin stand (zaehlt nicht mehr an der Glocke)
--   done_at  "Erledigt": der Eintrag steht nicht mehr in der Glocke; in der Liste der Push-Meldungen (Einstellungen) bleibt er
-- Bestehende Meldungen gelten als gesehen, damit die Glocke nach dem Update nicht mit alten Eintraegen aufspringt.
alter table alert_log add column seen_at timestamptz, add column done_at timestamptz;
update alert_log set seen_at = at;
