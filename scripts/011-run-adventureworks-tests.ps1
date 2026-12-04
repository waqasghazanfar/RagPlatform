$ErrorActionPreference = 'Stop'
# Runs the opt-in AdventureWorks integration tests against the container started by
# scripts/005-start-adventureworks.ps1, using its generated (ignored) secret files.
$repositoryRoot = Split-Path $PSScriptRoot -Parent
$secrets = Join-Path $repositoryRoot 'docker\secrets'
$readerPasswordFile = Join-Path $secrets 'adventureworks_reader_password'
if (-not (Test-Path $readerPasswordFile)) {
	throw "Missing $readerPasswordFile. Run .\scripts\005-start-adventureworks.ps1 -AcceptEula first."
}

$env:LOCALRAG_TEST_SQL_CONNECTION = 'Server=127.0.0.1,14333;Database=AdventureWorks2022;User Id=localrag_reader;Encrypt=True;TrustServerCertificate=True'
$env:LOCALRAG_TEST_SQL_PASSWORD_FILE = $readerPasswordFile
$env:LOCALRAG_TEST_SQL_ADMIN_PASSWORD_FILE = Join-Path $secrets 'adventureworks_sa_password'
$env:LOCALRAG_REQUIRE_INTEGRATION = '1'

$testProject = Join-Path $repositoryRoot 'tests\LocalRag.Ingestion.Worker.Tests\LocalRag.Ingestion.Worker.Tests.csproj'
dotnet test $testProject --filter 'FullyQualifiedName~AdventureWorks' --logger 'console;verbosity=normal'
exit $LASTEXITCODE
