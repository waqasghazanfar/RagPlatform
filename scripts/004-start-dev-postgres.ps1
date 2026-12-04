<#
.SYNOPSIS
Starts a persistent PostgreSQL container on loopback for running the LocalRag web app and worker
directly on the host (sync state, work queue, conversations and admin settings).

.DESCRIPTION
Idempotent. The Compose stack keeps its PostgreSQL private to the Compose network, so host runs
need their own instance. On first run this script generates the password into the ignored
docker/secrets directory (it is never printed) and starts the same PostgreSQL image as Compose,
pinned by digest, on 127.0.0.1 only, with its data in a named volume. Later runs start the existing
container. Databases are created by the application's migrations (`--init`); each configuration
profile uses its own database so that its sync state always matches its own Qdrant collection.

.EXAMPLE
.\scripts\004-start-dev-postgres.ps1
#>
[CmdletBinding()]
param(
	[ValidateRange(1024, 65535)]
	[int] $Port = 15432,
	[string] $ContainerName = 'localrag-dev-postgres',
	[string] $Image = 'postgres:17.6-alpine@sha256:ef257d85f76e48da1c64832459b59fcaba1a4dac97bf5d7450c77753542eee94'
)

$ErrorActionPreference = 'Stop'

$volumeName = 'localrag_dev_postgres_data'
$dockerDirectory = Join-Path (Split-Path $PSScriptRoot -Parent) 'docker'
$passwordPath = Join-Path (Join-Path $dockerDirectory 'secrets') 'dev_postgres_password'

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

$container = Invoke-DockerProbe @('container', 'inspect', '--format', '{{.State.Status}}', $ContainerName)
if (-not (Test-Path $passwordPath)) {
	$volume = Invoke-DockerProbe @('volume', 'inspect', $volumeName)
	if ($container.Succeeded -or $volume.Succeeded) {
		# The password is fixed when the data directory is initialised; a new file would not match it.
		throw "$passwordPath is missing but '$ContainerName' or volume '$volumeName' already exists. Restore the file, or remove both (docker rm -f $ContainerName; docker volume rm $volumeName) to start over."
	}

	# Letters and digits only, so the password is safe in connection strings.
	$alphabet = 'ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789'
	$bytes = New-Object byte[] 32
	$random = [System.Security.Cryptography.RandomNumberGenerator]::Create()
	try { $random.GetBytes($bytes) } finally { $random.Dispose() }
	New-Item -ItemType Directory -Path (Split-Path $passwordPath) -Force | Out-Null
	Set-Content -Path $passwordPath -Value (-join ($bytes | ForEach-Object { $alphabet[$_ % $alphabet.Length] })) -NoNewline -Encoding Ascii
}

if (-not $container.Succeeded) {
	Write-Output "Starting PostgreSQL container '$ContainerName' on 127.0.0.1:$Port..."
	Invoke-Docker @('run', '-d', '--name', $ContainerName,
		'-e', 'POSTGRES_USER=localrag', '-e', 'POSTGRES_DB=localrag',
		'-e', 'POSTGRES_PASSWORD_FILE=/run/secrets/postgres_password',
		'-v', "${passwordPath}:/run/secrets/postgres_password:ro",
		'-v', "${volumeName}:/var/lib/postgresql/data",
		'-p', "127.0.0.1:${Port}:5432",
		'--restart', 'unless-stopped',
		$Image) | Out-Null
}
elseif ("$($container.Output)".Trim() -ne 'running') {
	Invoke-Docker @('start', $ContainerName) | Out-Null
}

Write-Output 'Waiting for PostgreSQL to accept connections...'
$ready = $false
for ($attempt = 0; $attempt -lt 60 -and -not $ready; $attempt++) {
	$ready = (Invoke-DockerProbe @('exec', $ContainerName, 'pg_isready', '-h', '127.0.0.1', '-U', 'localrag', '-d', 'localrag')).Succeeded
	if (-not $ready) { Start-Sleep -Seconds 1 }
}
if (-not $ready) {
	throw "PostgreSQL in '$ContainerName' did not become ready. Inspect it with: docker logs $ContainerName"
}

Write-Output ''
Write-Output "PostgreSQL is ready on 127.0.0.1:$Port (container '$ContainerName', user 'localrag')."
Write-Output 'The AdventureWorks profile already uses it. For other host runs, set for example:'
Write-Output "  `$env:State__ConnectionString = 'Host=127.0.0.1;Port=$Port;Database=localrag;Username=localrag'"
Write-Output "  `$env:State__PasswordFile = '$passwordPath'"
