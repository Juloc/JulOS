-- Eigenes Hintergrundbild (docs/SHELL-UMBAU.md, Punkt 19): ein Bild je Benutzer, hoechstens 4 MB, vom Browser schon neu kodiert (PNG, JPEG oder WebP).
--   content_type  vom Server an der Signatur erkannt, nie vom Browser uebernommen
--   version       zaehlt jede Aenderung (ETag; andere Geraete laden danach neu)
create table user_wallpaper (
  user_id       uuid primary key references users (id) on delete cascade,
  content_type  text not null,
  data          bytea not null,
  version       integer not null default 1,
  updated_at    timestamptz not null default now()
);
