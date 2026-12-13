-- The AI app can say a chat ended (POST /api/tools/v1/chats/end): its grants end with ended_by 'chat_end'.
alter table tool_chat_grants drop constraint tool_chat_grants_ended_by_check;
alter table tool_chat_grants add constraint tool_chat_grants_ended_by_check check (ended_by in ('person', 'all', 'level', 'client', 'expired', 'chat_end'));
