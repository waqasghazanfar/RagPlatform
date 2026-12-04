[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$workerProject = Join-Path $root 'src\LocalRag.Ingestion.Worker\LocalRag.Ingestion.Worker.csproj'
$webProject = Join-Path $root 'src\LocalRag.Web\LocalRag.Web.csproj'
$workerDirectory = Split-Path $workerProject -Parent
$webDirectory = Split-Path $webProject -Parent

function Invoke-Checked {
	param([string] $File, [string[]] $Arguments)
	& $File @Arguments
	if ($LASTEXITCODE -ne 0) {
		throw "$File failed with exit code $LASTEXITCODE."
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
		catch [System.Net.WebException] {
			if ((Get-Date) -ge $deadline) {
				throw "Timed out waiting for $Uri. Last error: $($_.Exception.Message)"
			}
			Start-Sleep -Seconds 2
		}
	} while ((Get-Date) -lt $deadline)
	throw "Timed out waiting for $Uri."
}

function Assert-PortAvailable {
	param([int] $Port)
	if (Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue) {
		throw "Port $Port is already in use. Run .\scripts\007-stop-demo.ps1 (it also stops copies started from Visual Studio) or stop the other application or service, then retry."
	}
}

foreach ($tool in @('docker', 'dotnet', 'ollama')) {
	if (-not (Get-Command $tool -ErrorAction SilentlyContinue)) {
		throw "$tool was not found. Install the required tool before starting the demo."
	}
}
& docker info --format '{{.ServerVersion}}' | Out-Null
if ($LASTEXITCODE -ne 0) {
	throw 'Docker is not available. Start Docker Desktop and try again.'
}
Write-Warning 'This demo has no authentication. Check that the existing Qdrant ports are restricted to a trusted network.'

$webListeners = @(Get-NetTCPConnection -LocalPort 5000 -State Listen -ErrorAction SilentlyContinue)
$workerListeners = @(Get-NetTCPConnection -LocalPort 5081 -State Listen -ErrorAction SilentlyContinue)
if ($webListeners.Count -gt 0 -and $workerListeners.Count -gt 0) {
	$webDll = Join-Path $webDirectory 'bin\Debug\net10.0\LocalRag.Web.dll'
	$workerDll = Join-Path $workerDirectory 'bin\Debug\net10.0\LocalRag.Ingestion.Worker.dll'
	$webProcesses = @($webListeners | Select-Object -ExpandProperty OwningProcess -Unique | ForEach-Object { Get-CimInstance Win32_Process -Filter "ProcessId=$_" })
	$workerProcesses = @($workerListeners | Select-Object -ExpandProperty OwningProcess -Unique | ForEach-Object { Get-CimInstance Win32_Process -Filter "ProcessId=$_" })
	if (@($webProcesses | Where-Object { $_.CommandLine -and $_.CommandLine.Contains($webDll) }).Count -eq 1 -and
		@($workerProcesses | Where-Object { $_.CommandLine -and $_.CommandLine.Contains($workerDll) }).Count -eq 1) {
		Wait-ForEndpoint 'http://127.0.0.1:5081/health/live' 10
		Wait-ForEndpoint 'http://127.0.0.1:5000/health/ready' 10
		Write-Output 'Demo is already running: http://127.0.0.1:5000 (admin: http://127.0.0.1:5000/admin).'
		return
	}
}
Assert-PortAvailable 5000
Assert-PortAvailable 5081

foreach ($container in @('localrag-qdrant', 'localrag-dev-postgres', 'localrag-adventureworks')) {
	$previousPreference = $ErrorActionPreference
	$ErrorActionPreference = 'Continue'
	try {
		$status = & docker inspect --format '{{.State.Status}}' $container 2>$null
		$inspectExitCode = $LASTEXITCODE
	}
	finally {
		$ErrorActionPreference = $previousPreference
	}
	if ($inspectExitCode -ne 0) {
		throw "The existing demo container '$container' was not found. Follow the AdventureWorks setup in docs\03-getting-started.md; SQL Server setup requires accepting its licence."
	}
	if ($status.Trim() -ne 'running') {
		Write-Output "Starting $container..."
		Invoke-Checked 'docker' @('start', $container)
	}
}

foreach ($secret in @('dev_postgres_password', 'adventureworks_reader_password')) {
	if (-not (Test-Path -LiteralPath (Join-Path $root "docker\secrets\$secret"))) {
		throw "The existing demo secret $secret is missing. Restore it before starting the demo."
	}
}

Wait-ForEndpoint 'http://127.0.0.1:6333/readyz'
try {
	Invoke-WebRequest -Uri 'http://127.0.0.1:11434/api/tags' -UseBasicParsing -TimeoutSec 5 | Out-Null
}
catch [System.Net.WebException] {
	Assert-PortAvailable 11434
	Write-Output 'Starting Ollama...'
	Start-Process -FilePath (Get-Command ollama).Source -ArgumentList 'serve' -WindowStyle Minimized | Out-Null
	Wait-ForEndpoint 'http://127.0.0.1:11434/api/tags'
}

$expectedDigests = [ordered] @{
	'qwen3:8b' = '500a1f067a9f782620b40bee6f7b0c89e17ae61f686b92c24933e4ca4b2b8b41'
	'bge-m3' = '7907646426070047a77226ac3e684fbbe8410524f7b4a74d02837e43f2146bab'
}
$tags = Invoke-RestMethod -Uri 'http://127.0.0.1:11434/api/tags' -TimeoutSec 10
foreach ($name in $expectedDigests.Keys) {
	$model = $tags.models | Where-Object { $_.name -eq $name -or $_.name -eq "${name}:latest" } | Select-Object -First 1
	if ($null -eq $model) {
		throw "The required model '$name' is missing from the local Ollama server. Pull and verify it using scripts\003-pull-models.ps1, then retry."
	}
	if ($model.digest -ne $expectedDigests[$name]) {
		throw "The model '$name' does not match the pinned digest. Do not replace it without reviewing the existing index."
	}
}

Write-Output 'Building the web app and worker...'
Invoke-Checked 'dotnet' @('build', $workerProject, '--no-restore')
Invoke-Checked 'dotnet' @('build', $webProject, '--no-restore')

$previousEnvironment = $env:ASPNETCORE_ENVIRONMENT
$previousUrls = $env:ASPNETCORE_URLS
$previousDotnetEnvironment = $env:DOTNET_ENVIRONMENT
try {
	$env:ASPNETCORE_ENVIRONMENT = 'AdventureWorks'
	$env:DOTNET_ENVIRONMENT = 'AdventureWorks'
	$env:ASPNETCORE_URLS = 'http://127.0.0.1:5081'
	Write-Output 'Validating and initializing the existing AdventureWorks state and index...'
	Push-Location $workerDirectory
	try {
		Invoke-Checked 'dotnet' @('run', '--no-build', '--no-launch-profile', '--project', $workerProject, '--', '--init')
	}
	finally {
		Pop-Location
	}

	$workerDll = Join-Path $workerDirectory 'bin\Debug\net10.0\LocalRag.Ingestion.Worker.dll'
	$webDll = Join-Path $webDirectory 'bin\Debug\net10.0\LocalRag.Web.dll'
	Write-Output 'Starting the ingestion worker...'
	Start-Process -FilePath (Get-Command dotnet).Source -ArgumentList "`"$workerDll`"" -WorkingDirectory $workerDirectory -WindowStyle Minimized | Out-Null
	Wait-ForEndpoint 'http://127.0.0.1:5081/health/live'

	$env:ASPNETCORE_URLS = 'http://127.0.0.1:5000'
	Write-Output 'Starting the web app...'
	Start-Process -FilePath (Get-Command dotnet).Source -ArgumentList "`"$webDll`"" -WorkingDirectory $webDirectory -WindowStyle Minimized | Out-Null
	Wait-ForEndpoint 'http://127.0.0.1:5000/health/ready'
}
finally {
	$env:ASPNETCORE_ENVIRONMENT = $previousEnvironment
	$env:DOTNET_ENVIRONMENT = $previousDotnetEnvironment
	$env:ASPNETCORE_URLS = $previousUrls
}

Write-Output 'Demo ready: http://127.0.0.1:5000 (admin: http://127.0.0.1:5000/admin).'
Write-Output 'The web app and worker are running in separate minimized windows; close those windows to stop them.'
