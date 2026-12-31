#Requires -Version 7.2
[CmdletBinding()]
param([switch]$Browser)
$ErrorActionPreference = 'Stop'
Push-Location (Join-Path $PSScriptRoot '../..')
$instance = 'FleetChecks'
$name = 'FleetCi_' + [guid]::NewGuid().ToString('N')
$server = "(localdb)\$instance"
$created = $false
$priorTests = $env:FLEET_SQL_TESTS
$priorDb = $env:FLEET_CI_DATABASE

function Invoke-FleetSql([string]$Database, [string]$Sql) {
    $cn = [System.Data.SqlClient.SqlConnection]::new(
        "Server=$server;Database=$Database;Integrated Security=True;TrustServerCertificate=True;Pooling=False;Connect Timeout=45")
    try {
        $cn.Open()
        foreach ($batch in ($Sql -split '(?im)^\s*GO\s*$')) {
            if (!$batch.Trim()) { continue }
            $cmd = $cn.CreateCommand()
            $cmd.CommandTimeout = 90
            $cmd.CommandText = $batch
            [void]$cmd.ExecuteNonQuery()
        }
    } finally { $cn.Dispose() }
}

try {
    if (!(Get-Command SqlLocalDB.exe -ErrorAction SilentlyContinue)) {
        $exe = Get-ChildItem "$env:ProgramFiles/Microsoft SQL Server/*/Tools/Binn/SqlLocalDB.exe" |
            Sort-Object FullName -Descending | Select-Object -First 1
        if (!$exe) { throw 'SQL Server LocalDB is required.' }
        $env:PATH = "$($exe.DirectoryName);$env:PATH"
    }
    if ($instance -notin @(SqlLocalDB.exe info)) {
        SqlLocalDB.exe create $instance
        if ($LASTEXITCODE) { throw 'LocalDB creation failed' }
    }
    SqlLocalDB.exe start $instance
    if ($LASTEXITCODE) { throw 'LocalDB startup failed' }
    Invoke-FleetSql master "CREATE DATABASE [$name]"
    $created = $true
    $baseline = (Get-Content docs/database-install.sql -Raw -Encoding utf8).Replace('FleetPortfolioDemo',$name)
    Invoke-FleetSql master $baseline
    $scripts = @(Get-ChildItem docs/api/sql/*.sql | Sort-Object Name)
    if ($scripts.Count -lt 4) { throw 'Incomplete migration set' }
    foreach ($pass in 1,2) {
        foreach ($file in $scripts) {
            Write-Host "Migration $pass $($file.Name)"
            Invoke-FleetSql $name (Get-Content -LiteralPath $file.FullName -Raw -Encoding utf8)
        }
        Invoke-FleetSql $name @"
IF (SELECT COUNT(*) FROM Vehicles) <> 24 OR (SELECT COUNT(*) FROM Users) <> 8
    THROW 51000, 'Unexpected demo fixture', 1;
IF OBJECT_ID('dbo.DirectMessages') IS NULL OR OBJECT_ID('dbo.RepairRequestMessageReads') IS NULL
    THROW 51001, 'Missing chat schema', 1;
"@
    }
    $env:FLEET_SQL_TESTS = '1'
    $env:FLEET_CI_DATABASE = $name
    $results = Join-Path (Get-Location) "artifacts/results/$name"
    dotnet test FleetManagement.sln -c Release --no-build --logger 'trx;LogFilePrefix=fleet' --results-directory $results
    if ($LASTEXITCODE) { throw 'Tests failed' }
    $files = @(Get-ChildItem "$results/*.trx")
    if ($files.Count -ne 2) { throw 'Both API and desktop test results are required' }
    foreach ($file in $files) {
        [xml]$report = Get-Content $file.FullName -Raw
        $counts = $report.TestRun.ResultSummary.Counters
        if ([int]$counts.total -lt 1 -or $counts.passed -ne $counts.total) {
            throw "Failed or skipped tests in $($file.Name)"
        }
        $line = "Passed $($counts.passed) / $($counts.total) in $($file.Name)"
        Write-Host $line
        if ($env:GITHUB_STEP_SUMMARY) { Add-Content $env:GITHUB_STEP_SUMMARY "- $line" }
    }
    if ($Browser) {
        $rsa = [System.Security.Cryptography.RSA]::Create(2048)
        $req = [System.Security.Cryptography.X509Certificates.CertificateRequest]::new(
            'CN=localhost', $rsa, [System.Security.Cryptography.HashAlgorithmName]::SHA256,
            [System.Security.Cryptography.RSASignaturePadding]::Pkcs1)
        $cert = $req.CreateSelfSigned([DateTimeOffset]::UtcNow.AddMinutes(-1), [DateTimeOffset]::UtcNow.AddHours(1))
        $env:FLEET_TEST_PFX = Join-Path ([IO.Path]::GetTempPath()) "$name.pfx"
        $env:FLEET_TEST_KEY = [guid]::NewGuid().ToString('N')
        try {
            [IO.File]::WriteAllBytes($env:FLEET_TEST_PFX, $cert.Export(
                [System.Security.Cryptography.X509Certificates.X509ContentType]::Pfx, $env:FLEET_TEST_KEY))
            node tests/browser/live.cjs
            if ($LASTEXITCODE) { throw 'Browser regression failed' }
        } finally {
            $cert.Dispose()
            $rsa.Dispose()
            Remove-Item -LiteralPath $env:FLEET_TEST_PFX -ErrorAction SilentlyContinue
            $env:FLEET_TEST_PFX = $null
            $env:FLEET_TEST_KEY = $null
        }
        if ($env:GITHUB_STEP_SUMMARY) { Add-Content $env:GITHUB_STEP_SUMMARY '- Passed browser and SignalR regression' }
    }
} finally {
    $env:FLEET_SQL_TESTS = $priorTests
    $env:FLEET_CI_DATABASE = $priorDb
    try {
        # Only the unique database created by this invocation is disposable.
        if ($created -and $name -cmatch '^FleetCi_[0-9a-f]{32}$') {
            Invoke-FleetSql master "ALTER DATABASE [$name] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [$name];"
        }
    } finally { Pop-Location }
}
