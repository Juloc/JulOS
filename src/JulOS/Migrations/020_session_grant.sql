-- "For this session" (decision 121): a grant of ONE dangerous tool of an app the app marks as session-grantable, for one chat of one client. "tool" null is the normal grant (all normal tools of the app), as before; a tool grant covers
-- that tool and nothing else, and a normal grant never covers a tool grant's tool. The owner of the row stays the person (user_id). The open-grant index now includes the tool, so one chat can hold the normal grant and a tool grant.
alter table tool_chat_grants add column tool text check (tool is null or tool ~ '^[A-Za-z0-9_.:/-]{1,64}$');
drop index tool_chat_grants_open;
create unique index tool_chat_grants_open on tool_chat_grants (user_id, client_id, app_id, chat, (coalesce(tool, ''))) where ended_at is null;
