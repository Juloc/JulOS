-- LVN-01: when an app's AI entry is renewed, the old entry is no longer deleted inside the grant's transaction. It goes into ai_entries_pending (so it is removed only when the grant committed);
-- once it is gone the worker gives the new entry the app's real name (the old one held it until then). A row is also written, committed apart, for the NEW entry while the grant is open and
-- removed by the grant's transaction: when the grant does not commit, the row stays and the worker removes the entry that nobody holds.
alter table ai_entries_pending add column rename_id uuid;
alter table ai_entries_pending add column rename_to text;
