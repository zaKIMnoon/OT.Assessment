param(
    [string]$Server = 'localhost'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$database = 'OT_Assessment_Test_' + [guid]::NewGuid().ToString('N')
$stdout = Join-Path ([System.IO.Path]::GetTempPath()) "$database-out.log"
$stderr = Join-Path ([System.IO.Path]::GetTempPath()) "$database-err.log"
$oldConnectionString = $env:ConnectionStrings__Database
$oldUrls = $env:Urls
$oldSqlTestConnection = $env:OT_ASSESSMENT_SQL_TEST_CONNECTION
$created = $false
$process = $null
$testFailure = $null
$cleanupFailure = $null
Push-Location $root

try {
    & sqlcmd -S $Server -E -b -Q "CREATE DATABASE [$database];"
    if ($LASTEXITCODE -ne 0) { throw 'Could not create the isolated test database.' }
    $created = $true

    $schema = (Get-Content -Raw (Join-Path $root 'DatabaseGenerate.sql')).Replace('OT_Assessment_DB', $database)
    & sqlcmd -S $Server -E -b -Q $schema
    if ($LASTEXITCODE -ne 0) { throw 'Could not apply the database schema.' }

    $seed = @'
INSERT INTO dbo.CasinoWager (WagerId, AccountId, Username, GameName, Provider, Amount, CreatedDateTime) VALUES
('00000000-0000-0000-0000-000000000001','10000000-0000-0000-0000-000000000001','old','Game A','Provider A',10.25,'2025-01-01T10:00:00+00:00'),
('00000000-0000-0000-0000-000000000002','10000000-0000-0000-0000-000000000001','new','Game B','Provider B',20.75,'2025-01-02T10:00:00+00:00'),
('00000000-0000-0000-0000-000000000003','10000000-0000-0000-0000-000000000002','other','Game C','Provider C',25,'2025-01-03T10:00:00+00:00');
'@
    & sqlcmd -S $Server -E -d $database -b -Q $seed
    if ($LASTEXITCODE -ne 0) { throw 'Could not seed the test database.' }
    & sqlcmd -S $Server -E -b -Q $schema
    if ($LASTEXITCODE -ne 0) { throw 'Could not reapply the database schema.' }

    $listener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0)
    $listener.Start()
    $port = $listener.LocalEndpoint.Port
    $listener.Stop()
    $env:ConnectionStrings__Database = "Server=$Server;Database=$database;Integrated Security=SSPI;TrustServerCertificate=True"
    $env:Urls = "http://localhost:$port"
    $dll = Join-Path $root 'src\OT.Assessment.App\bin\Debug\net10.0\OT.Assessment.App.dll'
    if (-not (Test-Path $dll)) { throw 'Build OT.Assessment.App before running this test.' }
    $process = Start-Process -FilePath 'dotnet' -ArgumentList @('"' + $dll + '"') -PassThru `
        -RedirectStandardOutput $stdout -RedirectStandardError $stderr -WindowStyle Hidden

    $ready = $false
    for ($i = 0; $i -lt 40; $i++) {
        try {
            $top = Invoke-RestMethod "http://localhost:$port/api/player/topSpenders?count=2" -TimeoutSec 2
            $ready = $true
            break
        } catch {
            Start-Sleep -Milliseconds 250
        }
    }
    if (-not $ready) {
        $logs = (Get-Content $stdout, $stderr -Raw -ErrorAction SilentlyContinue) -join "`n"
        throw "API did not start or the top-spenders query failed. $logs"
    }
    if ($top.Count -ne 2 -or $top[0].username -ne 'new' -or
        $top[0].totalAmountSpend -ne 31 -or $top[1].totalAmountSpend -ne 25) {
        throw 'Top spenders returned incorrect totals, ordering or username.'
    }
    $page = Invoke-RestMethod "http://localhost:$port/api/player/10000000-0000-0000-0000-000000000001/casino?page=2&pageSize=1"
    if ($page.total -ne 2 -or $page.totalPages -ne 2 -or $page.data.Count -ne 1 -or $page.data[0].game -ne 'Game A') {
        throw 'Player pagination returned incorrect results.'
    }
    $empty = Invoke-RestMethod "http://localhost:$port/api/player/10000000-0000-0000-0000-000000000003/casino"
    if ($empty.total -ne 0 -or $empty.totalPages -ne 0 -or $empty.data.Count -ne 0) {
        throw 'The empty player page returned incorrect results.'
    }
    try {
        Invoke-WebRequest -UseBasicParsing "http://localhost:$port/api/player/topSpenders?count=0" | Out-Null
        throw 'Invalid count unexpectedly accepted.'
    } catch {
        if ($_.Exception.Response.StatusCode.value__ -ne 400) { throw }
    }
    Stop-Process -Id $process.Id
    $process.WaitForExit()
    $env:OT_ASSESSMENT_SQL_TEST_CONNECTION = "Server=$Server;Database=$database;Integrated Security=SSPI;TrustServerCertificate=True"
    & dotnet test (Join-Path $root 'test\OT.Assessment.Tests\OT.Assessment.Tests.csproj') --filter 'FullyQualifiedName~SqlIntegrationTests'
    if ($LASTEXITCODE -ne 0) { throw 'Stored procedure and Dapper integration test failed.' }
    Write-Output 'SQL schema, stored procedure, Dapper and GET integration checks passed.'
} catch {
    $testFailure = $_
} finally {
    if ($process -and -not $process.HasExited) {
        Stop-Process -Id $process.Id
        $process.WaitForExit()
    }
    $env:ConnectionStrings__Database = $oldConnectionString
    $env:Urls = $oldUrls
    $env:OT_ASSESSMENT_SQL_TEST_CONNECTION = $oldSqlTestConnection
    if ($created) {
        & sqlcmd -S $Server -E -b -l 8 -Q "ALTER DATABASE [$database] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [$database];"
        if ($LASTEXITCODE -ne 0) { $cleanupFailure = "Could not remove temporary test database $database." }
    }
    if (Test-Path $stdout) { Remove-Item -LiteralPath $stdout }
    if (Test-Path $stderr) { Remove-Item -LiteralPath $stderr }
    Pop-Location
}
if ($testFailure) {
    if ($cleanupFailure) { Write-Warning $cleanupFailure }
    throw $testFailure
}
if ($cleanupFailure) { throw $cleanupFailure }
