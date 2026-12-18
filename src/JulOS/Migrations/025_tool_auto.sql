-- The automatic mode of an AI client (decision 139): after ONE tap of the person ("Allow in all apps") the client works like Claude Code's auto mode in every app the person has a role in: reads and normal changes run, dangerous ones still wait for the person's yes.
-- `auto` is false for every client, the existing ones too: no client is automatic until the person taps. An explicit row in tool_client_apps wins over auto, so 'none' (new here) is a no per app that stays when auto is on.
alter table tool_clients add column auto boolean not null default false;
alter table tool_client_apps drop constraint tool_client_apps_level_check;
alter table tool_client_apps add constraint tool_client_apps_level_check check (level in ('none', 'read', 'propose'));
