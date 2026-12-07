# Working on JulOS

One container plus PostgreSQL, built on the shared base (version 2.0.0-dev.8, a copy in `base/`). The pages are built on the server from C# components; there is no build step for the browser.

- Rules: [CLAUDE.md](../CLAUDE.md) and [base/RULES.md](../base/RULES.md). How to build a page, a service, a component and the texts: [base/GUIDE.md](../base/GUIDE.md).
- The app's own code is in `src/JulOS/`: its definition and the four calls in `JulOSHost.cs`, the pages and services beside it, the texts in `Texts/de.txt` and `en.txt`, the SQL in `Migrations/`. `base/` is a copy of the base and is not edited here.
- The parts of the interface with their code: `http://localhost:8080/base/catalog` (when the app runs).
- Run without Docker: a PostgreSQL, then `BASE_DB="Host=...;Database=...;Username=...;Password=..." dotnet run --project src/JulOS`.
- Before every push: `base/tools/check.sh` (the build, the file rules, the tests with the page budgets, the walkthrough; `--quick` leaves the walkthrough out). Its last line is `check: green` or `check: red (...)`.
- The page budgets (`tests/JulOS.Tests/PageBudgetTests.cs`): every page with a fixed address is asked once with 10 000 made-up rows (`budget-seed.sql`) behind it; its service calls, trips to the database and HTML size are compared with its budget (default 3 calls, 3 trips, 100 kB; a page that needs more says why with `[Budget]`). Put the rows of each new list into `budget-seed.sql`.
- The walkthrough alone: `base/tools/walkthrough.sh`. It starts a throwaway instance, opens every place of the menu at 375, 820 and 1440 px, with and without script, reads the server time of every page, and puts pictures and `summary.md` into `~/.local/share/base-walkthrough/` (the last 3 runs). It needs Docker and a Chromium on the machine. Rows for it are in `scripts/walkthrough-seed.sql`, deeper pages in `scripts/walkthrough-pages.txt`.
- The README is the product page (DOC-01 to DOC-04): when the app changes what it does or how it looks, the README and its screenshots in `docs/screenshots/` change with it. `dev/screenshots.sh` makes them from nothing with the base's walkthrough (a throwaway instance, the made-up rows of `scripts/walkthrough-seed.sql`, every page of its `PAGES` at 375 px and 1440 px, light and dark); write the app's pages into `PAGES` and look at the pictures before they go in.
- Tests (TEST-01): `tests/TestDbGuard.cs` asks for the database. A missing test database skips the database tests on a developer's machine and fails them in CI (`CI=true`), so a workflow can never pass by skipping them.
- Renew the copy of the base: `scripts/sync-base.sh` in the base repository, pointed at this folder; `scripts/check-app.sh` shows drift and the file rules.
- Import the accounts of the old JulOS (step 3a of `../docs/ON-BASE.md`, decisions 7 to 10). The import reads a **restored backup**, never the live database, and fills an **empty** new database in one transaction:
  1. Restore the old backup into a database of its own that nobody uses (the old image: `backup restore FILE --key KEYFILE` or `--recovery-key`, see `../docs/BACKUP.md`, with `JULOS_DB` pointing at that database). Keep the old `secret.key` of that JulOS.
  2. Write the connection string of that staging database into a file (a command line shows in the process list) and run, next to the new stack (the new database and the key file of `BASE_DATA` are the app's own):
     `docker compose run --rm -v /path/to/old:/old:ro app import-accounts --staging-file /old/staging.txt --old-key /old/secret.key`
  3. It prints the counts per table (old, new, left out) and `import: ok`, or says why it wrote nothing. Passkeys work only while the setting `site.address` of the new JulOS is the old address.
  Without Docker: `BASE_DB=... BASE_DATA=... dotnet run --project src/JulOS -- import-accounts --staging-file FILE --old-key FILE`. The tests (`tests/JulOS.Tests/Import/`) build a made-up old JulOS in a throwaway database; they need `BASE_TEST_DB` with a user who may create databases.

