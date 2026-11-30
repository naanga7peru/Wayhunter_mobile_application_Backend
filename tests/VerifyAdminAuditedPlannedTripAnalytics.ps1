param([Parameter(Mandatory=$true)][Guid]$Actor)
$ErrorActionPreference = 'Stop'
$server = '(localdb)\WayhunterADM01Private'
$catalog = 'Wayhunter_Test_AdminBrowserCatalog_Admin7'
$instance = [regex]::Match(((sqllocaldb info WayhunterADM01Private) -join ' '), 'LOCALDB#[0-9A-F]{8}').Value
if ($LASTEXITCODE -ne 0 -or !$instance) { throw 'Expected a running private LocalDB instance.' }

function Open-VerifiedConnection {
    $connection = New-Object System.Data.SqlClient.SqlConnection(
        "Server=$server;Database=$catalog;Integrated Security=true;TrustServerCertificate=true;Connect Timeout=5")
    try {
        $connection.Open()
        $command = $connection.CreateCommand()
        try {
            $command.CommandText = "SELECT CASE WHEN CONVERT(int,SERVERPROPERTY('IsLocalDB'))=1 AND SERVERPROPERTY('InstanceName')=N'$instance' AND DB_NAME() COLLATE Latin1_General_100_BIN2=N'$catalog' THEN 1 ELSE 0 END"
            if ($command.ExecuteScalar() -ne 1) { throw 'Wrong SQL target.' }
        } finally { $command.Dispose() }
        return $connection
    } catch {
        $connection.Dispose()
        throw
    }
}

function New-Command($connection, $transaction, [Guid]$subject, [string]$sql) {
    $command = $connection.CreateCommand()
    $command.Transaction = $transaction
    $command.CommandText = $sql
    $null = $command.Parameters.AddWithValue('@actor', $subject)
    return $command
}

function Invoke-Scalar($connection, $transaction, [string]$sql) {
    $command = New-Command $connection $transaction $Actor $sql
    try { return $command.ExecuteScalar() } finally { $command.Dispose() }
}

function Read-Aggregate($connection, $transaction, [Guid]$subject, [bool]$upcoming) {
    $command = New-Command $connection $transaction $subject 'EXEC dbo.ReadScopedAdminPlannedTripCounts @actor, 90, @upcoming'
    $null = $command.Parameters.AddWithValue('@upcoming', $upcoming)
    try {
        $reader = $command.ExecuteReader()
        try {
            if (!$reader.Read()) { throw 'Missing procedure status.' }
            $status = $reader.GetInt32(0)
            $start = $null
            $count = 0L
            if ($status -eq 200) {
                $start = $reader.GetDateTime(1)
                if (!$reader.NextResult()) { throw 'Missing aggregate result.' }
                while ($reader.Read()) {
                    $date = $reader.GetDateTime(0)
                    if ($date -lt $start -or $date -ge $start.AddDays(90)) { throw 'Out-of-window bucket.' }
                    $count += $reader.GetInt64(1)
                }
            } elseif ($reader.NextResult()) { throw 'Denied request returned aggregate data.' }
            return @{ Status=$status; Start=$start; Count=$count }
        } finally { $reader.Dispose() }
    } finally { $command.Dispose() }
}

$auditCount = 'SELECT COUNT_BIG(*) FROM dbo.AdminTripReadAudit WHERE ActorId=@actor'
$exactGrants = "WHERE UserId=CONVERT(nvarchar(36),@actor) AND Permission='trips.directory.read' AND ResourceType='trip'"
$first = Open-VerifiedConnection
$second = $null
try {
    $second = Open-VerifiedConnection
    $timeoutCommand = $second.CreateCommand()
    try {
        $timeoutCommand.CommandText = 'SET LOCK_TIMEOUT 1000'
        $null = $timeoutCommand.ExecuteNonQuery()
    } finally { $timeoutCommand.Dispose() }
    $before = Invoke-Scalar $first $null $auditCount
    $tx = $first.BeginTransaction('Serializable')
    try {
        $today = [DateTime]::UtcNow.Date
        $future = Read-Aggregate $first $tx $Actor $true
        $past = Read-Aggregate $first $tx $Actor $false
        if ($future.Start -ne $today -or $past.Start -ne $today.AddDays(-90)) { throw 'Wrong UTC boundaries.' }
        $counted = $future.Count + $past.Count
        if ($counted -lt 1) { throw 'Demo actor has no eligible trips to verify auditing.' }
        if ((Invoke-Scalar $first $tx $auditCount) - $before -ne $counted) { throw 'Per-trip audit mismatch.' }
        if ((Read-Aggregate $first $tx ([Guid]::NewGuid()) $true).Status -ne 403) { throw 'Missing grant allowed.' }

        $sql = "UPDATE dbo.AdminBrowserReadGrants SET RevokedAtUtc=RevokedAtUtc $exactGrants;"
        try {
            $null = Invoke-Scalar $second $null $sql
            throw 'Concurrent grant write was expected to wait.'
        } catch {
            if ($_.Exception.GetBaseException().Number -ne 1222) { throw }
        }
    } finally { $tx.Rollback(); $tx.Dispose() }
    if ((Invoke-Scalar $first $null $auditCount) -ne $before) { throw 'Rollback left audit rows.' }

    foreach ($change in @('RevokedAtUtc=SYSUTCDATETIME()', 'ExpiresAtUtc=DATEADD(day,-1,SYSUTCDATETIME())')) {
        $tx = $first.BeginTransaction('Serializable')
        try {
            $updated = Invoke-Scalar $first $tx "UPDATE dbo.AdminBrowserReadGrants SET $change $exactGrants; SELECT @@ROWCOUNT;"
            if ($updated -lt 1) { throw 'Expected a demo trip grant.' }
            if ((Read-Aggregate $first $tx $Actor $true).Status -ne 403) { throw 'Inactive grant allowed.' }
            if ((Invoke-Scalar $first $tx $auditCount) -ne $before) { throw 'Denied request wrote audit rows.' }
        } finally { $tx.Rollback(); $tx.Dispose() }
    }

    $lock = $first.BeginTransaction('Serializable')
    try {
        $null = Invoke-Scalar $first $lock 'SELECT TOP (1) AuditId FROM dbo.AdminTripReadAudit WITH (TABLOCKX,HOLDLOCK) WHERE ActorId=@actor'
        $tx = $second.BeginTransaction('Serializable')
        try {
            $null = Read-Aggregate $second $tx $Actor ($future.Count -gt 0)
            throw 'Audit write failure returned a response.'
        } catch {
            if ($_.Exception.GetBaseException().Number -ne 1222) { throw }
        } finally {
            if ($tx.Connection) { $tx.Rollback() }
            $tx.Dispose()
        }
    } finally { $lock.Rollback(); $lock.Dispose() }
    if ((Invoke-Scalar $first $null $auditCount) -ne $before) { throw 'Audit failure left partial rows.' }
    Write-Output 'PASS: exact/missing/revoked/expired grants, UTC boundaries, per-trip audit, rollback, concurrent grant lock and audit failure.'
} finally {
    if ($second) { $second.Dispose() }
    $first.Dispose()
}
