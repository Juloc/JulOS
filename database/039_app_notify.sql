-- Hub, Teil (d): Meldungen von Apps (docs/SCOPE-HUB.md). Jede Person waehlt je App, ob deren Meldungen ueber JulOS kommen ("hub", Vorgabe: keine Zeile) oder von der App selbst ("app": ihre
-- eigene installierte Web-App; JulOS sendet dann nichts und sagt der App, dass sie selbst senden soll). Das Recht notify steht schon in der Pruefung von ai_apps.scopes.
create table app_notify_choice (
  user_id    uuid not null references users (id) on delete cascade,
  ai_app_id  uuid not null references ai_apps (id) on delete cascade,
  choice     text not null check (choice in ('hub', 'app')),
  primary key (user_id, ai_app_id)
);
