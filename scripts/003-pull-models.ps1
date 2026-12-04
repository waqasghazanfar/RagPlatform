[CmdletBinding()]
param(
	[switch] $UseContainer
)

$ErrorActionPreference = 'Stop'

function Get-PinnedOllamaModels {
	# Ollama tags are mutable; an embedding model change invalidates stored vectors.
	return [ordered] @{
		'qwen3:8b' = '500a1f067a9f782620b40bee6f7b0c89e17ae61f686b92c24933e4ca4b2b8b41'
		'bge-m3' = '7907646426070047a77226ac3e684fbbe8410524f7b4a74d02837e43f2146bab'
	}
}

if ($MyInvocation.InvocationName -eq '.') { return }
$expectedDigests = Get-PinnedOllamaModels

$ollamaHost = $env:OLLAMA_HOST
if ([string]::IsNullOrWhiteSpace($ollamaHost)) {
	$ollamaHost = 'http://127.0.0.1:11434'
}
elseif ($ollamaHost -notmatch '^https?://') {
	$ollamaHost = "http://$ollamaHost"
}

$tags = Invoke-RestMethod -Uri "$($ollamaHost.TrimEnd('/'))/api/tags" -TimeoutSec 10
foreach ($name in $expectedDigests.Keys) {
	$model = $tags.models | Where-Object { $_.name -eq $name -or $_.name -eq "$($name):latest" } | Select-Object -First 1
	if ($null -eq $model) {
		if ($UseContainer) {
			docker exec localrag-ollama ollama pull $name
		}
		else {
			ollama pull $name
		}
		if ($LASTEXITCODE -ne 0) {
			throw "Failed to pull $name (exit code $LASTEXITCODE)."
		}
		$tags = Invoke-RestMethod -Uri "$($ollamaHost.TrimEnd('/'))/api/tags" -TimeoutSec 10
		$model = $tags.models | Where-Object { $_.name -eq $name -or $_.name -eq "$($name):latest" } | Select-Object -First 1
		if ($null -eq $model) {
			throw "Ollama did not report the pulled $name model."
		}
	}
	if ($model.digest -ne $expectedDigests[$name]) {
		throw "$name digest mismatch. Expected $($expectedDigests[$name]); found $($model.digest). Review the model decision before continuing."
	}

	Write-Output "Verified $name digest $($model.digest)."
}
