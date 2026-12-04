[CmdletBinding()]
param(
	[Parameter(Mandatory = $true)]
	[ValidateNotNullOrEmpty()]
	[string] $ModelsPath,

	[ValidateRange(1, 65535)]
	[int] $Port = 21437,

	[ValidateNotNullOrEmpty()]
	[string] $ChatModel = 'qwen3:8b',

	[ValidateNotNullOrEmpty()]
	[string] $EmbeddingModel = 'bge-m3',

	[ValidateRange(1, 600)]
	[int] $TimeoutSeconds = 300,

	[switch] $PullModels
)

$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT') {
	throw 'The GPU Ollama launcher requires Windows.'
}
if (-not (Test-Path -LiteralPath $ModelsPath -PathType Container)) {
	throw 'ModelsPath must identify an existing Ollama model directory.'
}
$modelsDirectory = (Resolve-Path -LiteralPath $ModelsPath).ProviderPath
$ollama = Get-Command 'ollama.exe' -CommandType Application -ErrorAction Stop | Select-Object -First 1
$endpoint = "http://127.0.0.1:$Port"

$start = New-Object System.Diagnostics.ProcessStartInfo
$start.FileName = $ollama.Source
$start.Arguments = 'serve'
$start.UseShellExecute = $false
$start.EnvironmentVariables['OLLAMA_HOST'] = "127.0.0.1:$Port"
$start.EnvironmentVariables['OLLAMA_MODELS'] = $modelsDirectory
$start.EnvironmentVariables['OLLAMA_VULKAN'] = '1'
$start.EnvironmentVariables['OLLAMA_IGPU_ENABLE'] = '1'
$start.EnvironmentVariables['OLLAMA_NOPRUNE'] = '1'
$start.EnvironmentVariables['OLLAMA_NO_CLOUD'] = '1'
$start.EnvironmentVariables['OLLAMA_CONTEXT_LENGTH'] = '8192'
$start.EnvironmentVariables['OLLAMA_NUM_PARALLEL'] = '1'

$process = New-Object System.Diagnostics.Process
$process.StartInfo = $start
$started = $false
try {
	if (-not $process.Start()) {
		throw 'Failed to start the Ollama process.'
	}
	$started = $true
	$deadline = [DateTime]::UtcNow.AddSeconds([Math]::Min($TimeoutSeconds, 30))
	$listening = $false
	while ([DateTime]::UtcNow -lt $deadline) {
		if ($process.HasExited) {
			throw "Ollama exited before listening (exit code $($process.ExitCode))."
		}
		$listeners = @(Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue | Where-Object {
			$_.LocalAddress -eq '127.0.0.1' -or $_.LocalAddress -eq '0.0.0.0'
		})
		if ($listeners.Count -gt 0) {
			if ($listeners.Count -ne 1 -or $listeners[0].OwningProcess -ne $process.Id) {
				throw "Port $Port is owned by a different or ambiguous listener."
			}
			$listening = $true
			break
		}
		Start-Sleep -Milliseconds 250
	}
	if (-not $listening) {
		throw "Ollama did not listen on port $Port before the startup deadline."
	}

	$version = Invoke-RestMethod -Uri "$endpoint/api/version" -TimeoutSec 5
	if ($version.version -ne '0.40.16') {
		throw "Ollama version '$($version.version)' is not the validated version 0.40.16."
	}
	if ($PullModels) {
		$previousOllamaHost = $env:OLLAMA_HOST
		try {
			$env:OLLAMA_HOST = $endpoint
			& (Join-Path $PSScriptRoot '003-pull-models.ps1')
		}
		finally {
			$env:OLLAMA_HOST = $previousOllamaHost
		}
	}
	& (Join-Path $PSScriptRoot '009-verify-ollama-device.ps1') -ExpectedDevice Auto -Endpoint $endpoint -ChatModel $ChatModel -EmbeddingModel $EmbeddingModel -TimeoutSeconds $TimeoutSeconds
	if ($process.HasExited) {
		throw 'Ollama exited during GPU verification.'
	}
	Write-Output "Verified GPU Ollama is running at $endpoint. Keep this terminal open; stop it with Ctrl+C."
	$process.WaitForExit()
	if ($process.ExitCode -ne 0) {
		throw "Ollama exited with code $($process.ExitCode)."
	}
}
finally {
	if ($started -and -not $process.HasExited) {
		Stop-Process -Id $process.Id -ErrorAction Stop
		$process.WaitForExit()
	}
	$process.Dispose()
}
