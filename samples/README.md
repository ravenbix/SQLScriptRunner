# Sample Jobs

Three Jobs to try SQL Script Runner against a real SQL Server. They use the database `ssr_sample`.

| Job | Database | What it does |
|-----|----------|--------------|
| Setup test database | `master` | Drops `ssr_sample` and creates it again, empty. |
| Build sample schema | `ssr_sample` | Creates tables, a view and a procedure, and loads sample data. |
| Stress test: mixed results | `ssr_sample` | Runs 120 scripts with random waits. Some succeed, some fail, and some fail only on the first run. |

## Run the Jobs

1. Start SQL Server. For example, in Docker:
   `docker run -d --name ssr-sql -e ACCEPT_EULA=Y -e MSSQL_SA_PASSWORD=<password> -p 1433:1433 mcr.microsoft.com/mssql/server:2025-latest`
2. In SQL Script Runner, import `samples/sample-jobs.json`. The Jobs find their folders next to the file.
3. Run **Setup test database**. Type the `sa` password when the app asks for it.
4. Run **Build sample schema**.
5. Run **Stress test: mixed results**. The name of each file tells the expected result:
   - `_ok`: succeeds. The 3 `_ok_long` scripts wait 45-60 s, so you can try Force stop and Cancel.
   - `_fail_<kind>`: fails on every run.
   - `_retry`: fails on the first run. Resume, and it succeeds.

Run **Setup test database** again to start from an empty database. **Build sample schema** fails on a database that it already built.

The setup Job and the schema Job run one script at a time (Threads = 1), because each script needs the one before it.

## Change the Stress Job

Edit and run `tools/New-StressTestJob.ps1` (PowerShell 7). It replaces the folder `jobs/stress-test-mixed-results`.

## Automated tests

`SampleJobsTests` runs these Jobs when `SSR_TEST_SQLSERVER` is set. Set `SSR_TEST_STRESS=1` to also run the Stress Job. See `.env.example` in the repository root.
The tests drop `ssr_sample` when they finish.
