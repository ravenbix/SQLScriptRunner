-- Expected: succeeds.
-- Waits a random 0-5 s on each run.
DECLARE @wait datetime = DATEADD(millisecond, 0 + ABS(CHECKSUM(NEWID())) % 5001, 0);
WAITFOR DELAY @wait;
PRINT 'Done.';
