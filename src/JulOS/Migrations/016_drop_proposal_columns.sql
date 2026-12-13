-- Cleanup: tool_proposals.stp (the second factor of an Allow, gone with base decision 575) and tool_proposals.notified (the push notice is the base notifier's, nothing read it) are never read or written any more.
alter table tool_proposals drop column stp, drop column notified;
