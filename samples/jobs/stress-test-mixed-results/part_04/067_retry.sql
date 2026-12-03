-- Expected: fails on the first run and succeeds on a Rerun. The marker table stays, because no transaction is open.
-- Waits a random 0-5 s on each run.
DECLARE @wait datetime = DATEADD(millisecond, 0 + ABS(CHECKSUM(NEWID())) % 5001, 0);
WAITFOR DELAY @wait;

IF OBJECT_ID(N'stress.Retry067') IS NULL
BEGIN
    CREATE TABLE stress.Retry067 (CreatedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME());
    THROW 50001, N'Fails on the first run only. Rerun the script.', 1;
END
PRINT 'Succeeded on a Rerun.';
