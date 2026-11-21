[CmdletBinding()]
param(
	[Parameter(Mandatory = $true)]
	[ValidateSet('Web', 'Worker')]
	[string] $Service,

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
$verifier = Join-Path $PSScriptRoot 'verify-ollama-device.ps1'
& $verifier -ExpectedDevice Auto -Endpoint $Endpoint -ChatModel $ChatModel -EmbeddingModel $EmbeddingModel -TimeoutSeconds $TimeoutSeconds

$uri = [Uri] $Endpoint
$server = $uri.GetLeftPart([UriPartial]::Authority)
$root = Split-Path $PSScriptRoot -Parent
if ($Service -eq 'Web') {
	$project = Join-Path $root 'src\LocalRag.Web\LocalRag.Web.csproj'
	$appArguments = @(
		'--Llm:ProviderKind=OpenAiCompatible',
		"--Llm:Endpoint=$server/v1",
		"--Llm:ModelId=$ChatModel",
		"--Llm:EmbeddingModelId=$EmbeddingModel",
		"--Ingestion:EmbeddingModel=$EmbeddingModel"
	)
}
else {
	$project = Join-Path $root 'src\LocalRag.Ingestion.Worker\LocalRag.Ingestion.Worker.csproj'
	$appArguments = @(
		"--Ingestion:OllamaEndpoint=$server",
		"--Ingestion:EmbeddingModel=$EmbeddingModel"
	)
}

Write-Output "Starting $Service with the verified Ollama endpoint and models."
& dotnet run --no-launch-profile --project $project -- @appArguments
if ($LASTEXITCODE -ne 0) {
	throw "The $Service process exited with code $LASTEXITCODE."
}
