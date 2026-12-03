-- Expected: succeeds after a long wait. Use it to try Force stop and Cancel.
-- Waits a random 45-60 s on each run.
DECLARE @wait datetime = DATEADD(millisecond, 45000 + ABS(CHECKSUM(NEWID())) % 15001, 0);
WAITFOR DELAY @wait;
PRINT 'Done.';
