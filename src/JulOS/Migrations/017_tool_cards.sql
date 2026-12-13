-- AI suggestion cards (decision 110): the press of a card in the AI app comes as a proposal of kind "card" and is approved at once. tool_cards holds every card id that was asked for, once per client (the primary key: a used id is refused,
-- 409 card_used), the person it was for and whether it was approved at once ("immediate": the rows of the last hour are the rate of the person, 30 at most). tool_proposals.card marks a request whose yes came from a card (its statement then
-- carries via "card"); a request that fell back to the person's own approval is a normal one.
create table tool_cards (
  client_id   uuid not null references tool_clients (id) on delete cascade,
  card_id     text not null check (card_id ~ '^[A-Za-z0-9_-]{1,64}$'),
  user_id     uuid not null references users (id) on delete cascade,
  at          timestamptz not null,
  immediate   boolean not null default false,
  primary key (client_id, card_id)
);
create index tool_cards_user on tool_cards (user_id, at desc);
alter table tool_proposals add column card boolean not null default false;
