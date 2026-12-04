[CmdletBinding()]
param(
	[switch] $StopOllama
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent

if (-not (Get-Command docker -ErrorAction SilentlyContinue)) {
	throw 'Docker was not found. The demo has not been stopped.'
}
& docker info --format '{{.ServerVersion}}' | Out-Null
if ($LASTEXITCODE -ne 0) {
	throw 'Docker is not available. Start Docker Desktop and try again.'
}

# Matches both `dotnet <project>.dll` (006-start-demo.ps1) and the <project>.exe launcher (Visual Studio),
# from any configuration's output folder of this repository's projects.
$projects = @(
	@{ Name = 'web app'; Folder = (Join-Path $root 'src\LocalRag.Web\bin'); Assembly = 'LocalRag.Web' },
	@{ Name = 'ingestion worker'; Folder = (Join-Path $root 'src\LocalRag.Ingestion.Worker\bin'); Assembly = 'LocalRag.Ingestion.Worker' }
)
foreach ($project in $projects) {
	$folderPattern = [regex]::Escape($project.Folder)
	$assemblyPattern = [regex]::Escape($project.Assembly)
	$dllPattern = '^\s*"?[^"\r\n]*\\dotnet\.exe"?\s+"?' + $folderPattern + '\\[^"\r\n]+\\' + $assemblyPattern + '\.dll"?\s*$'
	$exePattern = '^\s*"?' + $folderPattern + '\\[^"\r\n]+\\' + $assemblyPattern + '\.exe"?\s*$'
	$processes = @(Get-CimInstance Win32_Process | Where-Object {
		$_.CommandLine -and (
			($_.Name -ieq 'dotnet.exe' -and $_.CommandLine -match $dllPattern) -or
			($_.Name -ieq "$($project.Assembly).exe" -and $_.CommandLine -match $exePattern))
	})
	foreach ($process in $processes) {
		Write-Output "Stopping demo $($project.Name) (PID $($process.ProcessId))..."
		Stop-Process -Id $process.ProcessId -ErrorAction Stop
		Wait-Process -Id $process.ProcessId -Timeout 30 -ErrorAction Stop
	}
	if ($processes.Count -eq 0) {
		Write-Output "Demo $($project.Name) is not running."
	}
}

$containers = @(& docker ps -a --format '{{.Names}}')
if ($LASTEXITCODE -ne 0) {
	throw 'Could not list Docker containers.'
}
foreach ($container in @('localrag-qdrant', 'localrag-dev-postgres', 'localrag-adventureworks')) {
	if ($containers -notcontains $container) {
		Write-Output "Container $container does not exist."
		continue
	}
	$status = & docker inspect --format '{{.State.Status}}' $container
	if ($LASTEXITCODE -ne 0) {
		throw "Could not inspect container $container."
	}
	if ($status.Trim() -eq 'running') {
		Write-Output "Stopping $container..."
		& docker stop --timeout 60 $container
		if ($LASTEXITCODE -ne 0) {
			throw "Could not stop container $container."
		}
		$exitCode = & docker inspect --format '{{.State.ExitCode}}' $container
		if ($LASTEXITCODE -ne 0) {
			throw "Could not inspect the exit status of container $container."
		}
		if ($exitCode.Trim() -eq '137') {
			Write-Warning "$container was forcibly stopped after its shutdown timeout; inspect its logs if it does not restart cleanly."
		}
	}
	else {
		Write-Output "Container $container is already stopped."
	}
}

if ($StopOllama) {
	$listeners = @(Get-NetTCPConnection -LocalPort 11434 -State Listen -ErrorAction SilentlyContinue | Select-Object -ExpandProperty OwningProcess -Unique)
	foreach ($processId in $listeners) {
		$process = Get-CimInstance Win32_Process -Filter "ProcessId=$processId"
		if ($null -eq $process -or $process.Name -ine 'ollama.exe' -or $process.CommandLine -notmatch '(?i)\bollama\.exe"?\s+serve\s*$') {
			throw "Port 11434 is not owned by an identifiable Ollama server; it was not stopped."
		}
		Write-Output "Stopping Ollama server (PID $processId)..."
		Stop-Process -Id $processId -ErrorAction Stop
		Wait-Process -Id $processId -Timeout 30 -ErrorAction Stop
	}
	if ($listeners.Count -eq 0) {
		Write-Output 'Ollama is not listening on port 11434.'
	}
}
else {
	Write-Output 'Ollama was left running because it may be shared. Use -StopOllama to stop its local server.'
}

Write-Output 'Demo stopped. Containers, volumes, data and secrets were preserved.'
