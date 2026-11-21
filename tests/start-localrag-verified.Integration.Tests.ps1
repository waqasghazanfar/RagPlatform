$launcher = Join-Path (Split-Path $PSScriptRoot -Parent) 'docker\start-localrag-verified.ps1'
$testMode = $env:LOCALRAG_STARTUP_GATE_TEST_MODE
$testEndpoint = $env:LOCALRAG_STARTUP_GATE_TEST_ENDPOINT

Describe 'Verified startup with a real local Ollama server' {
	BeforeEach {
		$global:StartupGateOriginalPath = $env:PATH
		$env:LOCALRAG_STARTUP_GATE_TEST_ARGS = Join-Path $TestDrive 'dotnet-arguments.txt'
		Remove-Item -LiteralPath $env:LOCALRAG_STARTUP_GATE_TEST_ARGS -ErrorAction SilentlyContinue
		Set-Content -Path (Join-Path $TestDrive 'dotnet.cmd') -Value @('@echo off', 'echo %* > "%LOCALRAG_STARTUP_GATE_TEST_ARGS%"', 'exit /b 0')
		$env:PATH = "$TestDrive;$env:PATH"
	}

	AfterEach {
		$env:PATH = $global:StartupGateOriginalPath
		Remove-Item Env:\LOCALRAG_STARTUP_GATE_TEST_ARGS -ErrorAction SilentlyContinue
		Remove-Variable StartupGateOriginalPath -Scope Global -ErrorAction SilentlyContinue
	}

	It 'starts only after both models report GPU residency' -Skip:($testMode -ne 'Gpu') {
		& $launcher -Service Web -Endpoint $testEndpoint | Out-Null
		$arguments = Get-Content -Raw $env:LOCALRAG_STARTUP_GATE_TEST_ARGS
		$arguments | Should Match 'LocalRag.Web.csproj.* -- --Llm:ProviderKind=OpenAiCompatible'
		$arguments | Should Match ([regex]::Escape("--Llm:Endpoint=$testEndpoint/v1"))
	}

	It 'does not start when an available GPU is not used' -Skip:($testMode -ne 'Cpu') {
		{ & $launcher -Service Web -Endpoint $testEndpoint } | Should Throw "Model 'qwen3:8b' is running without GPU memory; GPU execution is required."
		Test-Path $env:LOCALRAG_STARTUP_GATE_TEST_ARGS | Should Be $false
	}
}
