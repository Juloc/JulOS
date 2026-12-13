-- How people come into an app of the centre (docs/ON-BASE.md steps 3d and 3e, decision 28): the owner's decisions of 7 December 2026.
--   oidc_apps.registration   the mode of the app: invite (only the owner invites, the default), members (the people who have a role in the app may invite too),
--                            approval (anybody may ask for access and the owner approves), open (anybody may register and has the default role at once)
--   oidc_apps.default_role   the role a person gets who comes in by themselves or by a member's invitation; null: the app's lowest role (the last of its list)
--   app_invites              what an invitation is for: the roles the person gets in the apps, written to oidc_roles when they finish the invitation (the base's hook, in the same transaction)
--   app_requests             a person who asked for access to an app (mode approval) and waits for the owner
-- Rows of a person go with the person, rows of an app with the app. A role is a text the app's list holds; nothing here is checked against the list but when it is used.
alter table oidc_apps add column registration text not null default 'invite' check (registration in ('invite', 'members', 'approval', 'open'));
alter table oidc_apps add column default_role text;

create table app_invites (
  user_id  uuid not null references users (id) on delete cascade,
  app_id   uuid not null references oidc_apps (id) on delete cascade,
  role     text not null,
  primary key (user_id, app_id)
);

create table app_requests (
  user_id     uuid not null references users (id) on delete cascade,
  app_id      uuid not null references oidc_apps (id) on delete cascade,
  created_at  timestamptz not null default now(),
  primary key (user_id, app_id)
);
create index app_requests_app_idx on app_requests (app_id, created_at);
