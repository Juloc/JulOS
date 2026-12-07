-- Rows for the page budget test (PageBudgetTests): run once, before the pages are asked, with the id of the test person as $1.
-- Made-up data only (SEC-06). Every list of the app should have 10 000 rows here, so a page that asks in a loop or draws everything is red.
-- JulOS has no list yet; the rows come with the tables (step 3 of docs/ON-BASE.md).
select 1 where $1::uuid is not null;
