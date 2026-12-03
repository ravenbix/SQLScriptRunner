-- Expected: fails on every run (pk_violation).
-- Waits a random 0-5 s on each run.
DECLARE @wait datetime = DATEADD(millisecond, 0 + ABS(CHECKSUM(NEWID())) % 5001, 0);
WAITFOR DELAY @wait;
CREATE TABLE #Key (Id int PRIMARY KEY);
INSERT #Key (Id) VALUES (1), (1);
