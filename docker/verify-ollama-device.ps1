[CmdletBinding()]
param(
	[Parameter(Mandatory = $true)]
	[ValidateSet('Gpu', 'Cpu')]
	[string] $ExpectedDevice,

	[ValidateNotNullOrEmpty()]
	[string] $Endpoint = 'http://127.0.0.1:11434',

	[ValidateNotNullOrEmpty()]
	[string] $ChatModel = 'qwen3:8b',

	[ValidateNotNullOrEmpty()]
	[string] $EmbeddingModel = 'nomic-embed-text',

	[ValidateRange(1, 600)]
	[int] $TimeoutSeconds = 300
)

$ErrorActionPreference = 'Stop'
$uri = $null
if (-not [Uri]::TryCreate($Endpoint, [UriKind]::Absolute, [ref] $uri) -or
	$uri.Scheme -notin @('http', 'https') -or
	-not [string]::IsNullOrEmpty($uri.UserInfo) -or
	$uri.AbsolutePath -ne '/' -or $uri.Query -or $uri.Fragment) {
	throw 'Endpoint must be an absolute HTTP(S) server origin without credentials, path, query, or fragment.'
}
$server = $uri.GetLeftPart([UriPartial]::Authority)

function Get-NormalizedModelName([string] $Name) {
	$lastSegment = ($Name -split '/')[-1]
	if ($lastSegment -notmatch ':') {
		return "${Name}:latest"
	}
	return $Name
}

function Assert-ModelDevice([string] $ModelName) {
	$running = Invoke-RestMethod -Uri "$server/api/ps" -TimeoutSec $TimeoutSeconds
	$expectedName = Get-NormalizedModelName $ModelName
	$matches = @($running.models | Where-Object {
		$_.name -and (Get-NormalizedModelName $_.name) -eq $expectedName
	})
	if ($matches.Count -ne 1) {
		throw "Expected exactly one loaded model matching '$ModelName'; found $($matches.Count)."
	}

	$model = $matches[0]
	$vram = [long] 0
	$size = [long] 0
	if ($null -eq $model.size_vram -or $null -eq $model.size -or
		-not [long]::TryParse([string] $model.size_vram, [ref] $vram) -or
		-not [long]::TryParse([string] $model.size, [ref] $size) -or
		$size -le 0 -or $vram -lt 0 -or $vram -gt $size) {
		throw "Model '$ModelName' did not report valid size and GPU memory values."
	}
	if ($ExpectedDevice -eq 'Gpu' -and $vram -eq 0) {
		throw "Model '$ModelName' is running without GPU memory; GPU execution is required."
	}
	if ($ExpectedDevice -eq 'Cpu' -and $vram -ne 0) {
		throw "Model '$ModelName' reported GPU memory, but CPU execution was expected."
	}
	Write-Output "Verified ${ModelName}: GPU memory $vram bytes, model memory $size bytes."
}

$chatBody = @{
	model = $ChatModel
	prompt = 'Reply with the word ready.'
	stream = $false
	think = $false
	keep_alive = '3m'
	options = @{ num_predict = 8 }
} | ConvertTo-Json -Depth 4
$chat = Invoke-RestMethod -Uri "$server/api/generate" -Method Post -ContentType 'application/json' -Body $chatBody -TimeoutSec $TimeoutSeconds
if ($null -eq $chat.eval_count -or $chat.eval_count -le 0) {
	throw "Chat model '$ChatModel' did not generate any tokens."
}
Assert-ModelDevice $ChatModel

$embeddingBody = @{
	model = $EmbeddingModel
	input = 'Local GPU verification sample.'
	keep_alive = '3m'
} | ConvertTo-Json -Depth 4
$embedding = Invoke-RestMethod -Uri "$server/api/embed" -Method Post -ContentType 'application/json' -Body $embeddingBody -TimeoutSec $TimeoutSeconds
if ($null -eq $embedding.embeddings -or @($embedding.embeddings).Count -ne 1 -or @($embedding.embeddings[0]).Count -eq 0) {
	throw "Embedding model '$EmbeddingModel' did not return one non-empty embedding."
}
Assert-ModelDevice $EmbeddingModel
