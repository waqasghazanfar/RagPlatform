$ErrorActionPreference = 'Stop'

ollama pull qwen3:8b
if ($LASTEXITCODE -ne 0) {
	throw "Failed to pull qwen3:8b (exit code $LASTEXITCODE)."
}

ollama pull nomic-embed-text
if ($LASTEXITCODE -ne 0) {
	throw "Failed to pull nomic-embed-text (exit code $LASTEXITCODE)."
}

$expectedDigest = '500a1f067a9f782620b40bee6f7b0c89e17ae61f686b92c24933e4ca4b2b8b41'
$ollamaHost = $env:OLLAMA_HOST
if ([string]::IsNullOrWhiteSpace($ollamaHost)) {
	$ollamaHost = 'http://127.0.0.1:11434'
}
elseif ($ollamaHost -notmatch '^https?://') {
	$ollamaHost = "http://$ollamaHost"
}

$tags = Invoke-RestMethod -Uri "$($ollamaHost.TrimEnd('/'))/api/tags" -TimeoutSec 10
$model = $tags.models | Where-Object { $_.name -eq 'qwen3:8b' } | Select-Object -First 1
if ($null -eq $model) {
	throw 'Ollama did not report the pulled qwen3:8b model.'
}
if ($model.digest -ne $expectedDigest) {
	throw "qwen3:8b digest mismatch. Expected $expectedDigest; found $($model.digest). Review the model decision before continuing."
}

Write-Output "Verified qwen3:8b digest $($model.digest)."
