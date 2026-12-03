$ErrorActionPreference = 'Stop'
$repositoryRoot = Split-Path $PSScriptRoot -Parent
$testProject = Join-Path $repositoryRoot 'tests\LocalRag.Orchestration.Tests\LocalRag.Orchestration.Tests.csproj'
$timestamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$resultsPath = Join-Path $env:TEMP "localrag-embedding-evaluation-$timestamp.csv"

$env:LOCALRAG_RUN_EMBEDDING_EVALUATION = '1'
$env:LOCALRAG_EMBEDDING_EVALUATION_RESULTS = $resultsPath
if ([string]::IsNullOrWhiteSpace($env:LOCALRAG_EMBEDDING_EVAL_MODELS)) {
	$env:LOCALRAG_EMBEDDING_EVAL_MODELS = 'nomic-embed-text,qwen3-embedding:0.6b,bge-m3'
}

Write-Output "Evaluating embedding models: $env:LOCALRAG_EMBEDDING_EVAL_MODELS"
Write-Output "Results file: $resultsPath"
dotnet test $testProject --filter 'FullyQualifiedName~EmbeddingLanguageEvaluationTests' --logger 'console;verbosity=detailed'
exit $LASTEXITCODE
