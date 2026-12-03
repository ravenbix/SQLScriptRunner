#!/usr/bin/env pwsh
# Generates the "Stress test: mixed results" Job in samples/jobs/stress-test-mixed-results. Run it again after a change: it replaces the folder.
# The mix is fixed by the script number, so the same files come out each time. The waits are random when the scripts run.
param(
    [int]$Count = 120,
    [int]$Folders = 6
)
$ErrorActionPreference = 'Stop'

$target = Join-Path $PSScriptRoot '..' 'jobs' 'stress-test-mixed-results'
if (Test-Path $target) { Remove-Item $target -Recurse -Force }

$longScripts = 25, 65, 105
$failKinds = 'throw', 'divzero', 'missing_object', 'pk_violation', 'open_transaction'
$perFolder = [math]::Ceiling($Count / $Folders)

function Get-Wait([int]$minMs, [int]$maxMs) {
    @"
-- Waits a random $($minMs / 1000)-$($maxMs / 1000) s on each run.
DECLARE @wait datetime = DATEADD(millisecond, $minMs + ABS(CHECKSUM(NEWID())) % $($maxMs - $minMs + 1), 0);
WAITFOR DELAY @wait;
"@
}

$failBodies = @{
    throw            = "THROW 50000, N'Fails on purpose: THROW.', 1;"
    divzero          = 'SELECT 1 / 0 AS Fails;'
    missing_object   = 'SELECT * FROM stress.TableThatDoesNotExist;'
    pk_violation     = "CREATE TABLE #Key (Id int PRIMARY KEY);`nINSERT #Key (Id) VALUES (1), (1);"
    open_transaction = "BEGIN TRANSACTION;`nSELECT 1 AS LeftOpen;"
}

$failIndex = 0
for ($i = 1; $i -le $Count; $i++) {
    $number = $i.ToString('000')
    if ($i % 10 -eq 3) {
        $kind = $failKinds[$failIndex++ % $failKinds.Count]
        $name = "${number}_fail_$kind"
        $body = "-- Expected: fails on every run ($kind).`n" + (Get-Wait 0 5000) + "`n" + $failBodies[$kind]
    }
    elseif ($i % 10 -eq 7) {
        $name = "${number}_retry"
        $body = "-- Expected: fails on the first run and succeeds on a Rerun. The marker table stays, because no transaction is open.`n" +
            (Get-Wait 0 5000) + "`n" + @"

IF OBJECT_ID(N'stress.Retry$number') IS NULL
BEGIN
    CREATE TABLE stress.Retry$number (CreatedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME());
    THROW 50001, N'Fails on the first run only. Rerun the script.', 1;
END
PRINT 'Succeeded on a Rerun.';
"@
    }
    elseif ($longScripts -contains $i) {
        $name = "${number}_ok_long"
        $body = "-- Expected: succeeds after a long wait. Use it to try Force stop and Cancel.`n" + (Get-Wait 45000 60000) + "`nPRINT 'Done.';"
    }
    else {
        $name = "${number}_ok"
        $body = "-- Expected: succeeds.`n" + (Get-Wait 0 5000) + "`nPRINT 'Done.';"
    }
    $folder = Join-Path $target ('part_' + ([math]::Floor(($i - 1) / $perFolder) + 1).ToString('00'))
    New-Item -ItemType Directory -Force $folder | Out-Null
    # LF and no byte order mark, the same on every OS.
    [IO.File]::WriteAllText((Join-Path $folder "$name.sql"), ($body -replace "`r`n", "`n") + "`n")
}
Write-Host "Wrote $Count scripts to $target"
