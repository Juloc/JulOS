-- The id the connected apps know a person by (the "sub" of the sign-in centre, docs/ON-BASE.md step 3).
-- It is not the person's id and not their name: a random uuid that stays the same for the life of the person, so an app that stored it keeps finding them.
-- The import of the old JulOS writes the old users.oidc_sub here, so the apps do not notice the move; a new person gets one made by the default.
-- The table is JulOS's own: the base's users table has no such column (its hub_sub is the other direction, the id this app has at a hub).
create table person_sub (
  user_id  uuid primary key references users (id) on delete cascade,
  sub      uuid not null unique default gen_random_uuid()
);
