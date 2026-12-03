$ErrorActionPreference = 'Stop'
$repositoryRoot = Split-Path $PSScriptRoot -Parent
$testProject = Join-Path $repositoryRoot 'tests\LocalRag.Orchestration.Tests\LocalRag.Orchestration.Tests.csproj'
$timestamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$resultsPath = Join-Path $env:TEMP "localrag-chat-evaluation-$timestamp.csv"

$env:LOCALRAG_RUN_EVALUATION = '1'
$env:LOCALRAG_EVALUATION_RESULTS = $resultsPath
if ([string]::IsNullOrWhiteSpace($env:LOCALRAG_EVAL_MODELS)) {
	$env:LOCALRAG_EVAL_MODELS = 'qwen3:8b'
}

Write-Output "Evaluating models: $env:LOCALRAG_EVAL_MODELS"
Write-Output "Results file: $resultsPath"
dotnet test $testProject --filter 'FullyQualifiedName~ChatQualityEvaluationTests.EvaluateModels_AgainstFixedQuestionSet' --logger 'console;verbosity=detailed'
exit $LASTEXITCODE
