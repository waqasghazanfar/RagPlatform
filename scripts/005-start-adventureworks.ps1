<#
.SYNOPSIS
Starts a local SQL Server 2022 Developer container with the Microsoft AdventureWorks2022 sample
database, prepared as LocalRag's ingestion and SQL-tool test source.

.DESCRIPTION
Idempotent. On first run it generates the sa and read-only reader passwords into the ignored
docker/secrets directory (they are never printed), downloads and verifies the official
AdventureWorks2022.bak, and starts the container on 127.0.0.1 only. Every run (re)applies
scripts/adventureworks/setup-adventureworks.sql: restore if missing, SQL Server 2012 compatibility
level, change tracking on the mapped tables, and the localrag_reader login with read-only access.

SQL Server Developer edition is licensed for development and test only. Running this script
requires accepting the SQL Server EULA (https://go.microsoft.com/fwlink/?linkid=857698) with
-AcceptEula. The AdventureWorks sample is published under the MIT licence.

The SQL Server image exists for linux/amd64 only. On Apple silicon pass -Platform linux/amd64 (and
turn on Rosetta emulation in Docker Desktop).

.EXAMPLE
.\scripts\005-start-adventureworks.ps1 -AcceptEula
#>
[CmdletBinding()]
param(
	[switch] $AcceptEula,
	[ValidateRange(1024, 65535)]
	[int] $Port = 14333,
	[string] $ContainerName = 'localrag-adventureworks',
	[string] $Image = 'mcr.microsoft.com/mssql/server:2022-CU28-ubuntu-22.04@sha256:4525e3efac9f3e241cb003bb2ff2a82818b502f37e12049d788b1a9fa7e13b7f',
	[ValidateSet('', 'linux/amd64')]
	[string] $Platform = ''
)

$ErrorActionPreference = 'Stop'
if (-not $AcceptEula) {
	throw 'SQL Server Developer edition requires accepting its EULA (https://go.microsoft.com/fwlink/?linkid=857698). Re-run with -AcceptEula.'
}

$backupUrl = 'https://github.com/Microsoft/sql-server-samples/releases/download/adventureworks/AdventureWorks2022.bak'
$backupSha256 = 'D17567ADB1521F972E1DC183A7216CEA869C4580B5D75632425BCADBAF82CE5E'
$volumeName = 'localrag_adventureworks_data'
$dockerDirectory = Join-Path (Split-Path $PSScriptRoot -Parent) 'docker'
$secretsDirectory = Join-Path $dockerDirectory 'secrets'
$cacheDirectory = Join-Path $dockerDirectory '.cache'
$saPasswordPath = Join-Path $secretsDirectory 'adventureworks_sa_password'
$readerPasswordPath = Join-Path $secretsDirectory 'adventureworks_reader_password'
$backupPath = Join-Path $cacheDirectory 'AdventureWorks2022.bak'
$setupScriptPath = Join-Path (Join-Path $PSScriptRoot 'adventureworks') 'setup-adventureworks.sql'
$sqlcmd = '/opt/mssql-tools18/bin/sqlcmd'

function Invoke-Docker {
	param([Parameter(Mandatory)] [string[]] $Arguments)
	& docker @Arguments
	if ($LASTEXITCODE -ne 0) {
		throw "docker $($Arguments[0]) failed with exit code $LASTEXITCODE."
	}
}

# Probes that are expected to fail sometimes: Windows PowerShell turns redirected native stderr
# into terminating errors when ErrorActionPreference is Stop.
function Invoke-DockerProbe {
	param([Parameter(Mandatory)] [string[]] $Arguments)
	$previous = $ErrorActionPreference
	$ErrorActionPreference = 'Continue'
	try {
		$output = & docker @Arguments 2>$null
		return [pscustomobject] @{ Succeeded = $LASTEXITCODE -eq 0; Output = $output }
	}
	finally {
		$ErrorActionPreference = $previous
	}
}

function Get-OrCreatePassword {
	param([Parameter(Mandatory)] [string] $Path)
	if (Test-Path $Path) {
		return (Get-Content -Path $Path -Raw).TrimEnd("`r", "`n")
	}

	# Letters and digits only (safe in connection strings and T-SQL literals), plus one character
	# from each class so the SQL Server password policy is always met.
	$alphabet = 'ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789'
	$bytes = New-Object byte[] 32
	$random = [System.Security.Cryptography.RandomNumberGenerator]::Create()
	try { $random.GetBytes($bytes) } finally { $random.Dispose() }
	$password = 'Aa9' + (-join ($bytes | ForEach-Object { $alphabet[$_ % $alphabet.Length] }))
	New-Item -ItemType Directory -Path (Split-Path $Path) -Force | Out-Null
	Set-Content -Path $Path -Value $password -NoNewline -Encoding Ascii
	return $password
}

$saPassword = Get-OrCreatePassword -Path $saPasswordPath
$readerPassword = Get-OrCreatePassword -Path $readerPasswordPath

$container = Invoke-DockerProbe @('container', 'inspect', '--format', '{{.State.Status}}', $ContainerName)
if (-not $container.Succeeded) {
	Write-Output "Starting SQL Server container '$ContainerName' on 127.0.0.1:$Port..."
	$platformArguments = @()
	if ($Platform) {
		$platformArguments = @('--platform', $Platform)
	}
	Invoke-Docker (@('run', '-d', '--name', $ContainerName) + $platformArguments + @(
		'-e', 'ACCEPT_EULA=Y', '-e', 'MSSQL_PID=Developer', '-e', 'MSSQL_MEMORY_LIMIT_MB=2048',
		'-e', "MSSQL_SA_PASSWORD=$saPassword",
		'-p', "127.0.0.1:${Port}:1433",
		'-v', "${volumeName}:/var/opt/mssql",
		'--restart', 'unless-stopped',
		$Image)) | Out-Null
}
elseif ("$($container.Output)".Trim() -ne 'running') {
	Invoke-Docker @('start', $ContainerName) | Out-Null
}

Write-Output 'Waiting for SQL Server to accept connections...'
$ready = $false
for ($attempt = 0; $attempt -lt 60 -and -not $ready; $attempt++) {
	$ready = (Invoke-DockerProbe @('exec', '-e', "SQLCMDPASSWORD=$saPassword", $ContainerName,
		$sqlcmd, '-S', 'localhost', '-U', 'sa', '-C', '-b', '-Q', 'SELECT 1')).Succeeded
	if (-not $ready) { Start-Sleep -Seconds 2 }
}
if (-not $ready) {
	throw "SQL Server in '$ContainerName' did not become ready. Inspect it with: docker logs $ContainerName"
}

$database = & docker exec -e "SQLCMDPASSWORD=$saPassword" $ContainerName $sqlcmd `
	-S localhost -U sa -C -b -h -1 -W -Q "SET NOCOUNT ON; SELECT CASE WHEN DB_ID(N'AdventureWorks2022') IS NULL THEN 0 ELSE 1 END"
if ($LASTEXITCODE -ne 0 -or @($database).Count -ne 1 -or "$database".Trim() -notin @('0', '1')) {
	throw 'Could not determine whether the AdventureWorks2022 database exists.'
}
if ("$database".Trim() -eq '0') {
	if (-not (Test-Path $backupPath) -or (Get-FileHash $backupPath -Algorithm SHA256).Hash -ne $backupSha256) {
		Write-Output 'Downloading AdventureWorks2022.bak (about 200 MB)...'
		New-Item -ItemType Directory -Path $cacheDirectory -Force | Out-Null
		$ProgressPreference = 'SilentlyContinue'
		Invoke-WebRequest -UseBasicParsing -Uri $backupUrl -OutFile $backupPath -TimeoutSec 1800
		$actual = (Get-FileHash $backupPath -Algorithm SHA256).Hash
		if ($actual -ne $backupSha256) {
			Remove-Item $backupPath -Force
			throw "AdventureWorks2022.bak SHA-256 mismatch. Expected $backupSha256; found $actual."
		}
	}
	Invoke-Docker @('exec', $ContainerName, 'mkdir', '-p', '/var/opt/mssql/backup')
	Invoke-Docker @('cp', $backupPath, "${ContainerName}:/var/opt/mssql/backup/AdventureWorks2022.bak")
}
else {
	Write-Output 'AdventureWorks2022 already exists; skipping the backup download and copy.'
}
Invoke-Docker @('cp', $setupScriptPath, "${ContainerName}:/tmp/setup-adventureworks.sql")

Write-Output 'Preparing AdventureWorks2022 (restore on first run, change tracking, read-only login)...'
Invoke-Docker @('exec', '-e', "SQLCMDPASSWORD=$saPassword", '-e', "ReaderPassword=$readerPassword",
	'-e', 'BackupPath=/var/opt/mssql/backup/AdventureWorks2022.bak',
	$ContainerName, $sqlcmd, '-S', 'localhost', '-U', 'sa', '-C', '-b', '-i', '/tmp/setup-adventureworks.sql')

# Verify the reader login can read data and change tracking before reporting success.
Invoke-Docker @('exec', '-e', "SQLCMDPASSWORD=$readerPassword", $ContainerName, $sqlcmd,
	'-S', 'localhost', '-U', 'localrag_reader', '-d', 'AdventureWorks2022', '-C', '-b', '-h', '-1', '-Q',
	"SET NOCOUNT ON; SELECT CONCAT('reader check: ', COUNT(*), ' descriptions, change tracking min version ', CHANGE_TRACKING_MIN_VALID_VERSION(OBJECT_ID('Production.ProductDescription'))) FROM Production.ProductDescription")

Write-Output ''
Write-Output "AdventureWorks2022 is ready on 127.0.0.1:$Port (container '$ContainerName')."
Write-Output 'Then start the host PostgreSQL and run the worker (and web app) with the AdventureWorks launch profile:'
Write-Output '  .\scripts\004-start-dev-postgres.ps1'
Write-Output '  dotnet run --project .\src\LocalRag.Ingestion.Worker --launch-profile AdventureWorks -- --init'
Write-Output '  dotnet run --project .\src\LocalRag.Ingestion.Worker --launch-profile AdventureWorks'
Write-Output "Its connection string has no password; the password is read from $readerPasswordPath via Sql:PasswordFile."
