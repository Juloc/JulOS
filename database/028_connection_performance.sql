-- "Leistung vor Aussehen" je Desktop-Verbindung (docs/ARCHITECTURE.md, Display engine): das RDP-Ziel soll an der Darstellung sparen
-- (kein Hintergrundbild, keine Animationen, keine Themes, keine Schriftglaettung). Standard aus; alte Zeilen bleiben, wie sie waren.
alter table connections add column performance boolean not null default false;
