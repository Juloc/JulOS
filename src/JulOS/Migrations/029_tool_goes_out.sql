-- Decision 147: a request for a tool that gives something to the outside. Only a yes on the sheet for exactly its values runs it: no card, no yes for the chat, no session.
alter table tool_proposals add column goes_out boolean not null default false;
