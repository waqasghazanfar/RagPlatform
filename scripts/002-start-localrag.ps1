[CmdletBinding()]
param(
	[switch] $InfrastructureOnly,
	[switch] $NativeOllama
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$dockerDirectory = Join-Path $root 'docker'
$envFile = Join-Path $root '.env'
$secretDirectory = Join-Path $dockerDirectory 'secrets'
$secretFile = Join-Path $secretDirectory 'postgres_password'
$composeFile = Join-Path $dockerDirectory 'docker-compose.yml'
$overrideFile = Join-Path $dockerDirectory 'docker-compose.override.yml'
$composeArgs = @('compose', '--env-file', $envFile, '-f', $composeFile, '-f', $overrideFile)

function Invoke-Docker {
	param([string[]] $DockerArguments)

	& docker @DockerArguments
	if ($LASTEXITCODE -ne 0) {
		throw "Docker command failed with exit code $LASTEXITCODE."
	}
}

function Wait-ForEndpoint {
	param([string] $Uri, [int] $TimeoutSeconds = 120)

	$deadline = (Get-Date).AddSeconds($TimeoutSeconds)
	do {
		try {
			Invoke-WebRequest -Uri $Uri -UseBasicParsing -TimeoutSec 5 | Out-Null
			return
		}
		catch {
			if ((Get-Date) -ge $deadline) {
				throw "Timed out waiting for $Uri. Last error: $($_.Exception.Message)"
			}
			Start-Sleep -Seconds 2
		}
	} while ((Get-Date) -lt $deadline)

	throw "Timed out waiting for $Uri."
}

function Wait-ForWorkerHealth {
	param([int] $TimeoutSeconds = 120)

	$deadline = (Get-Date).AddSeconds($TimeoutSeconds)
	do {
		$status = & docker inspect --format '{{if .State.Health}}{{.State.Health.Status}}{{else}}{{.State.Status}}{{end}}' localrag-ingestion
		if ($LASTEXITCODE -ne 0) { throw 'Could not inspect the ingestion worker container.' }
		switch ("$status".Trim()) {
			'healthy' { return }
			'unhealthy' { throw 'The ingestion worker is unhealthy. Inspect it with: docker logs localrag-ingestion' }
			'exited' { throw 'The ingestion worker exited. Inspect it with: docker logs localrag-ingestion' }
			'dead' { throw 'The ingestion worker stopped. Inspect it with: docker logs localrag-ingestion' }
		}
		if ((Get-Date) -ge $deadline) { throw 'Timed out waiting for the ingestion worker health check. Inspect it with: docker logs localrag-ingestion' }
		Start-Sleep -Seconds 2
	} while ($true)
}

if ($MyInvocation.InvocationName -eq '.') { return }

if (-not (Get-Command docker -ErrorAction SilentlyContinue)) {
	throw 'Docker was not found. Install and start Docker Desktop first.'
}
& docker info --format '{{.ServerVersion}}' | Out-Null
if ($LASTEXITCODE -ne 0) {
	throw 'Docker is not available. Start Docker Desktop and try again.'
}

if (-not (Test-Path -LiteralPath $envFile)) {
	if (Test-Path -LiteralPath $secretFile) {
		throw 'The root .env file is missing but the PostgreSQL password file exists. Restore the original .env rather than generating new secrets.'
	}
	foreach ($volume in @('postgres_data', 'qdrant_storage')) {
		$existingVolumes = @(& docker volume ls -q --filter "label=com.docker.compose.volume=$volume")
		if ($LASTEXITCODE -ne 0) {
			throw 'Could not check existing Docker volumes.'
		}
		if ($existingVolumes.Count -gt 0) {
			throw "Existing Docker volumes labelled $volume were found. Restore the original .env and PostgreSQL password instead of generating new secrets."
		}
	}

	New-Item -ItemType Directory -Force -Path $secretDirectory | Out-Null
	$rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
	try {
		$bytes = New-Object byte[] 32
		$rng.GetBytes($bytes)
		$key = [BitConverter]::ToString($bytes).Replace('-', '').ToLowerInvariant()
		$rng.GetBytes($bytes)
		$password = [BitConverter]::ToString($bytes).Replace('-', '').ToLowerInvariant()
		$secretStream = [System.IO.File]::Open($secretFile, [System.IO.FileMode]::CreateNew)
		try {
			$passwordBytes = [System.Text.Encoding]::ASCII.GetBytes($password)
			$secretStream.Write($passwordBytes, 0, $passwordBytes.Length)
		}
		finally {
			$secretStream.Dispose()
		}
		$passwordPath = (Resolve-Path -LiteralPath $secretFile).Path.Replace('\', '/')
		$envStream = [System.IO.File]::Open($envFile, [System.IO.FileMode]::CreateNew)
		try {
			$envBytes = [System.Text.Encoding]::ASCII.GetBytes("QDRANT_API_KEY=$key`nLOCALRAG_POSTGRES_PASSWORD_FILE=$passwordPath`n")
			$envStream.Write($envBytes, 0, $envBytes.Length)
		}
		finally {
			$envStream.Dispose()
		}
	}
	finally {
		$rng.Dispose()
	}
	Write-Output 'Created local Compose secrets. Keep .env and docker\secrets private and backed up.'
}

$infrastructureServices = @('qdrant')
if (-not $NativeOllama) {
	$infrastructureServices += 'ollama'
}
Write-Output "Starting $($infrastructureServices -join ' and ')..."
Invoke-Docker ($composeArgs + @('up', '-d') + $infrastructureServices)
Wait-ForEndpoint 'http://127.0.0.1:6333/readyz'
Wait-ForEndpoint 'http://127.0.0.1:11434/api/tags'

Write-Output 'Downloading and verifying the configured models...'
$previousOllamaHost = $env:OLLAMA_HOST
try {
	$env:OLLAMA_HOST = 'http://127.0.0.1:11434'
	if ($NativeOllama) {
		& (Join-Path $PSScriptRoot '003-pull-models.ps1')
	}
	else {
		& (Join-Path $PSScriptRoot '003-pull-models.ps1') -UseContainer
	}
}
finally {
	$env:OLLAMA_HOST = $previousOllamaHost
}

if ($InfrastructureOnly) {
	Write-Output 'Qdrant and the pinned models are ready. The web app and worker were not started (-InfrastructureOnly).'
	return
}

Write-Output 'Building and starting the application...'
Invoke-Docker ($composeArgs + @('up', '-d', '--build'))
Wait-ForEndpoint 'http://127.0.0.1:8080/health/ready'
Wait-ForWorkerHealth
Invoke-Docker ($composeArgs + @('ps'))
Write-Output 'LocalRag is ready at http://127.0.0.1:8080. SQL Server must be configured separately.'
