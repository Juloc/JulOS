-- Decision 106: the AI app reaches an app's tools only through the app's live link (decision 32). The table tool_apps (003_tools.sql), the address and
-- the id an owner wrote by hand (decision 24), was a stopgap; the owner forbids stopgaps, every app is linked, and live had no row in it. Dropped with its index.
drop table tool_apps;
