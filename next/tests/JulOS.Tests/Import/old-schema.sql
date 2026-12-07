-- A frozen copy of the old JulOS's migrations that make the tables the accounts import reads (users, recovery_codes, instance_settings, security_audit, oidc_sub, passkeys):
-- database/001, 021, 024, 025 and 027 of the old project, byte for byte, in order. The new JulOS replaces the folder database/ at the switch, so the tests keep their own copy.

-- ==== 001_accounts_and_connections.sql ====
-- Konten, Wiederherstellungscodes, Sitzungen und gespeicherte Verbindungen.
-- Es wird nie ein Passwort im Klartext gespeichert; Sitzungen stehen nur als SHA-256-Wert in der Tabelle.

create table users (
  id              uuid primary key default gen_random_uuid(),
  name            text not null,
  password_hash   text not null,
  totp_secret     text not null,
  totp_confirmed  boolean not null default false,
  totp_last_step  bigint not null default 0,
  created_at      timestamptz not null default now()
);
create unique index users_name_key on users (lower(name));

create table recovery_codes (
  user_id    uuid not null references users (id) on delete cascade,
  code_hash  text not null,
  primary key (user_id, code_hash)
);

create table sessions (
  hash        text primary key,
  user_id     uuid not null references users (id) on delete cascade,
  created_at  timestamptz not null,
  last_seen   timestamptz not null,
  rotated_at  timestamptz not null,
  prev_hash   text,
  prev_until  timestamptz,
  user_agent  text,
  ip          text
);
create index sessions_user_idx on sessions (user_id);
create index sessions_prev_idx on sessions (prev_hash) where prev_hash is not null;

create table connections (
  id          uuid primary key default gen_random_uuid(),
  user_id     uuid not null references users (id) on delete cascade,
  name        text not null,
  kind        text not null check (kind in ('desktop', 'terminal', 'screen')),
  host        text not null,
  port        integer not null check (port between 1 and 65535),
  username    text not null default '',
  sort        integer not null default 0,
  created_at  timestamptz not null default now()
);
create index connections_user_idx on connections (user_id, sort);

-- ==== 021_security.sql ====
-- Sicherheit (docs/SECURITY-REVIEW.md, F-01, F-02, F-03, F-04, F-10; docs/ARCHITECTURE.md, "Einstellungen der Instanz"):
--   instance_settings  Einstellungen der ganzen Instanz (nicht je Benutzer), ein JSON-Wert je Schluessel, vom Server geprueft (InstanceSettings).
--                      Eine Umgebungsvariable ist nur der Rueckfall, solange hier nichts steht. Keine Geheimnisse ausser dem umhuellten Schluessel (backup.recovery).
--   security_audit     Verlauf der Aenderungen an diesen Einstellungen und der Freigaben (Step-up): wer, was, wann. Nie ein Code, nie ein Schluessel.
--   sessions.step_up_until / step_up_once
--                      Bis wann die Sitzung fuer Aktionen freigegeben ist (frischer Code aus der Authenticator-App); once: die Freigabe gilt fuer genau eine Aktion ("immer fragen").
-- Nichts wird geloescht oder umgeschrieben; users.totp_secret wird beim Start verschluesselt (TotpMigration), nicht hier.
create table instance_settings (
  key         text primary key,
  value       jsonb not null,
  updated_at  timestamptz not null default now()
);

create table security_audit (
  id         bigserial primary key,
  at         timestamptz not null default now(),
  user_name  text not null,
  event      text not null,
  detail     text
);

alter table sessions add column step_up_until timestamptz;
alter table sessions add column step_up_once boolean not null default false;

-- ==== 024_oidc.sql ====
-- Anmelde-Zentrale (OpenID Connect, docs/SIGN-IN.md): JulOS ist die eine Anmelde-Stelle fuer die eigenen Apps.
--   users.oidc_sub       die stabile, nicht erratbare Kennung einer Person ("sub" im Token); nicht der Benutzername, nicht die interne Id
--   oidc_apps            die registrierten Apps: client_id, nur der SHA-256 des Geheimnisses (256 Bit Zufall, nie im Klartext), exakte Rueckkehr-Adressen, die Rollen, die die App kennt
--   oidc_roles           je Person und App eine Rolle; kein Eintrag heisst kein Zugang (der Eigentuemer hat in jeder App admin, ohne Eintrag)
--   oidc_codes           Codes des Authorization-Code-Ablaufs: nur als Hash, einmalig, hoechstens 60 Sekunden, an App, Adresse, PKCE und JulOS-Sitzung gebunden
--   oidc_tokens          die Zugriffs-Token fuer /oidc/userinfo (undurchsichtig, nur als Hash, 5 Minuten)
--   oidc_grants          je JulOS-Sitzung und App, die ein Token bekam: "sid" und wen es betrifft. Endet die Sitzung, geht daran das Logout-Token an die App.
--                        session_id und user_id sind keine Fremdschluessel: der Eintrag muss die Sitzung und das Konto ueberleben, damit die App noch erfaehrt, dass sie endet.
--   oidc_logouts         die Warteschlange der Logout-Token (Back-Channel Logout) mit Wiederholungen und Ergebnis
--   oidc_keys            die Signaturschluessel (ES256): oeffentlicher Teil im Klartext, privater Teil mit dem Server-Schluessel (SecretBox) verschluesselt und nur beim aktiven Schluessel
-- Nichts wird geloescht oder umgeschrieben.
alter table users add column oidc_sub uuid not null default gen_random_uuid();
create unique index users_oidc_sub_key on users (oidc_sub);

create table oidc_apps (
  id                 uuid primary key default gen_random_uuid(),
  name               text not null,
  client_id          text not null unique,
  secret_hash        text not null,
  redirect_uris      text[] not null,
  post_logout_uris   text[] not null default '{}',
  backchannel_uri    text,
  roles              text[] not null,
  enabled            boolean not null default true,
  created_at         timestamptz not null default now(),
  secret_changed_at  timestamptz not null default now()
);
create unique index oidc_apps_name_key on oidc_apps (lower(name));

create table oidc_roles (
  app_id   uuid not null references oidc_apps (id) on delete cascade,
  user_id  uuid not null references users (id) on delete cascade,
  role     text not null,
  primary key (app_id, user_id)
);

create table oidc_codes (
  hash            text primary key,
  app_id          uuid not null references oidc_apps (id) on delete cascade,
  user_id         uuid not null references users (id) on delete cascade,
  session_id      uuid not null,
  redirect_uri    text not null,
  code_challenge  text not null,
  nonce           text,
  scope           text not null,
  auth_time       timestamptz not null,
  expires_at      timestamptz not null,
  used_at         timestamptz
);
create index oidc_codes_expires_idx on oidc_codes (expires_at);

create table oidc_tokens (
  hash        text primary key,
  app_id      uuid not null references oidc_apps (id) on delete cascade,
  user_id     uuid not null references users (id) on delete cascade,
  session_id  uuid not null,
  code_hash   text not null,
  scope       text not null,
  expires_at  timestamptz not null
);
create index oidc_tokens_code_idx on oidc_tokens (code_hash);
create index oidc_tokens_expires_idx on oidc_tokens (expires_at);

create table oidc_grants (
  session_id  uuid not null,
  app_id      uuid not null references oidc_apps (id) on delete cascade,
  user_id     uuid not null,
  sub         uuid not null,
  user_name   text not null,
  sid         text not null,
  issued_at   timestamptz not null default now(),
  primary key (session_id, app_id)
);

create table oidc_logouts (
  id          bigint generated always as identity primary key,
  app_id      uuid not null references oidc_apps (id) on delete cascade,
  sub         uuid not null,
  user_name   text not null,
  sid         text not null,
  reason      text not null,
  created_at  timestamptz not null default now(),
  attempts    integer not null default 0,
  next_at     timestamptz not null default now(),
  done_at     timestamptz,
  result      text
);
create index oidc_logouts_open_idx on oidc_logouts (next_at) where done_at is null;

create table oidc_keys (
  id              uuid primary key default gen_random_uuid(),
  kid             text not null unique,
  alg             text not null,
  public_key      bytea not null,
  private_sealed  bytea,
  created_at      timestamptz not null default now(),
  retired_at      timestamptz
);
-- genau ein aktiver Schluessel (zwei gleichzeitige erste Anfragen erzeugen so nicht zwei)
create unique index oidc_keys_one_active on oidc_keys ((true)) where retired_at is null;

-- ==== 025_oidc_hardening.sql ====
-- Anmelde-Zentrale, Nachbesserung nach dem Sicherheits-Review (docs/SIGN-IN.md):
--   oidc_apps.backchannel_private  die Adresse fuer das Abmelden darf im lokalen Netz liegen (10.x, 172.16-31.x, 192.168.x, fc00::/7). Standard: nein. Loopback und Link-Local (Metadaten) sind nie erlaubt.
-- Nichts wird geloescht oder umgeschrieben. Der Eigentuemer steht in instance_settings ('oidc.owner'), nicht hier.
alter table oidc_apps add column backchannel_private boolean not null default false;

-- ==== 027_passkeys.sql ====
-- Passkeys (docs/PASSKEYS.md): Anmelden und Freigeben mit WebAuthn, neben Passwort und Authenticator-App.
--   passkeys            ein Eintrag je Passkey einer Person. Gespeichert wird nur, was die Pruefung braucht: Credential-Id und oeffentlicher Schluessel
--                       (der private bleibt im Geraet), Zaehler, Name, AAGUID (Art des Authenticators), Backup-Merker (synchronisierbar, gesichert) und Zeiten.
--                       Keine Attestation, kein User-Handle (er wird aus users.id abgeleitet), nichts Biometrisches.
--   passkey_challenges  offene Herausforderungen. Gespeichert wird nur der SHA-256 der 32 Byte, nie die Herausforderung selbst; sie gilt 5 Minuten und wird beim
--                       Pruefen geloescht (delete ... returning), gilt also hoechstens einmal. user_id und session_id binden Registrieren und Freigabe an die Sitzung, die sie angefordert hat;
--                       ip (nur bei 'login', vor der Sitzung): je Adresse gibt es nur wenige offene, neue verdraengen die aeltesten dieser Adresse.
--   sessions.strength   womit sich die Sitzung angemeldet hat: 'password' (Passwort mit Code oder Wiederherstellungscode) oder 'passkey'. Daraus entsteht amr im ID-Token der Anmelde-Zentrale.
-- Nichts Vorhandenes wird umgeschrieben: alle bisherigen Sitzungen sind 'password'.
create table passkeys (
  id              uuid primary key default gen_random_uuid(),
  user_id         uuid not null references users (id) on delete cascade,
  credential_id   bytea not null unique check (octet_length(credential_id) between 16 and 1023),
  public_key      bytea not null,
  sign_count      bigint not null default 0 check (sign_count >= 0),
  name            text not null check (char_length(name) between 1 and 60),
  aaguid          uuid,
  backup_eligible boolean not null default false,
  backed_up       boolean not null default false,
  created_at      timestamptz not null default now(),
  last_used_at    timestamptz
);
create index passkeys_user_idx on passkeys (user_id, created_at);

create table passkey_challenges (
  hash        bytea primary key,
  purpose     text not null check (purpose in ('register', 'login', 'step_up')),
  user_id     uuid references users (id) on delete cascade,
  session_id  uuid,
  ip          text,
  expires_at  timestamptz not null
);
create index passkey_challenges_expires_idx on passkey_challenges (expires_at);

alter table sessions add column strength text not null default 'password' check (strength in ('password', 'passkey'));

-- the app links (old migrations 026, 034 to 037, 043 and 046, cut to what the import reads) and the notify choice (039)
create table ai_apps (
  id            uuid primary key default gen_random_uuid(),
  name          text not null,
  key_hash      bytea not null unique,
  key_hint      text not null,
  active        boolean not null default true,
  allowed       text[] not null default '{}',
  scopes        text[] not null default array['ai']::text[],
  created_at    timestamptz not null default now()
);
create table app_links (
  id           uuid primary key default gen_random_uuid(),
  origin       text not null,
  name         text not null,
  ai_app_id    uuid references ai_apps (id) on delete set null,
  oidc_app_id  uuid references oidc_apps (id) on delete set null,
  return_uri   text not null default '',
  linked_at    timestamptz not null default now(),
  revoked_at   timestamptz,
  ai_remote_id uuid,
  generation   bigint not null default 1
);
create unique index app_links_origin on app_links (lower(origin));
create table app_notify_choice (
  user_id    uuid not null references users (id) on delete cascade,
  ai_app_id  uuid not null references ai_apps (id) on delete cascade,
  choice     text not null check (choice in ('hub', 'app')),
  primary key (user_id, ai_app_id)
);

create table schema_migrations (id text primary key, applied_at timestamptz not null default now());
insert into schema_migrations (id) values ('001_accounts_and_connections'), ('021_security'), ('024_oidc'), ('025_oidc_hardening'), ('027_passkeys');
