-- The "Stress test: mixed results" Job keeps its marker tables in this schema. Its scripts run in parallel, so none of them can create it.
EXEC ssr_sample.sys.sp_executesql N'CREATE SCHEMA stress;';
