$launcher = Join-Path (Split-Path $PSScriptRoot -Parent) 'docker\start-localrag-verified.ps1'

Describe 'Verified LocalRag launcher' {
	BeforeEach {
		$global:VerifiedLauncherFixture = @{
			ChatVram = 800
			EmbeddingVram = 200
			ChatModel = 'qwen3:8b'
			EmbeddingModel = 'nomic-embed-text:latest'
			Offline = $false
			OriginalPath = $env:PATH
		}
		$env:LOCALRAG_TEST_ARG_FILE = Join-Path $TestDrive 'dotnet-arguments.txt'
		Remove-Item -LiteralPath $env:LOCALRAG_TEST_ARG_FILE -ErrorAction SilentlyContinue
		$env:LOCALRAG_TEST_EXIT_CODE = '0'
		$fakeDotnet = Join-Path $TestDrive 'dotnet.cmd'
		Set-Content -Path $fakeDotnet -Value @('@echo off', 'echo %* > "%LOCALRAG_TEST_ARG_FILE%"', 'exit /b %LOCALRAG_TEST_EXIT_CODE%')
		$env:PATH = "$TestDrive;$env:PATH"
		Mock Get-NetTCPConnection { return [pscustomobject] @{ LocalAddress = '127.0.0.1'; OwningProcess = 1234 } }
		Mock Get-CimInstance {
			param($ClassName, $Filter)
			if ($ClassName -eq 'Win32_Process') {
				return [pscustomobject] @{ ExecutablePath = 'C:\Ollama\ollama.exe'; CommandLine = 'C:\Ollama\ollama.exe serve' }
			}
			if ($ClassName -eq 'Win32_VideoController') {
				return [pscustomobject] @{ PNPDeviceID = 'PCI\VEN_8086&DEV_7D51' }
			}
			throw "Unexpected CIM class: $ClassName"
		}
		Mock Invoke-RestMethod {
			param($Uri, $Method, $ContentType, $Body, $TimeoutSec)
			if ($global:VerifiedLauncherFixture.Offline) { throw 'Model server unavailable.' }
			if ($Uri -like '*/api/generate') { return @{ eval_count = 2 } }
			if ($Uri -like '*/api/embed') { return @{ embeddings = ,@(0.1, 0.2) } }
			if ($Uri -like '*/api/ps') {
				return @{ models = @(
					[pscustomobject] @{ name = $global:VerifiedLauncherFixture.ChatModel; size = 1000; size_vram = $global:VerifiedLauncherFixture.ChatVram },
					[pscustomobject] @{ name = $global:VerifiedLauncherFixture.EmbeddingModel; size = 300; size_vram = $global:VerifiedLauncherFixture.EmbeddingVram }
				) }
			}
			throw "Unexpected URL: $Uri"
		}
	}

	AfterEach {
		$env:PATH = $global:VerifiedLauncherFixture.OriginalPath
		Remove-Item Env:\LOCALRAG_TEST_ARG_FILE, Env:\LOCALRAG_TEST_EXIT_CODE -ErrorAction SilentlyContinue
		Remove-Variable VerifiedLauncherFixture -Scope Global -ErrorAction SilentlyContinue
	}

	It 'starts the web app with the verified endpoint and model options' {
		& $launcher -Service Web -Endpoint 'http://127.0.0.1:21436' | Out-Null
		$arguments = Get-Content -Raw $env:LOCALRAG_TEST_ARG_FILE
		$arguments | Should Match '^run --no-launch-profile --project '
		$arguments | Should Match 'LocalRag.Web.csproj.* -- --Llm:ProviderKind=OpenAiCompatible'
		$arguments | Should Match '--Llm:ProviderKind=OpenAiCompatible'
		$arguments | Should Match '--Llm:Endpoint=http://127\.0\.0\.1:21436/v1'
		$arguments | Should Match '--Llm:ModelId=qwen3:8b'
		$arguments | Should Match '--Llm:EmbeddingModelId=nomic-embed-text'
		$arguments | Should Match '--Ingestion:EmbeddingModel=nomic-embed-text'
	}

	It 'starts the worker with the verified endpoint and embedding model' {
		& $launcher -Service Worker -Endpoint 'http://127.0.0.1:21436' | Out-Null
		$arguments = Get-Content -Raw $env:LOCALRAG_TEST_ARG_FILE
		$arguments | Should Match 'LocalRag.Ingestion.Worker.csproj'
		$arguments | Should Match '--Ingestion:OllamaEndpoint=http://127\.0\.0\.1:21436'
		$arguments | Should Match '--Ingestion:EmbeddingModel=nomic-embed-text'
	}

	It 'uses the same custom models for verification and application startup' {
		$global:VerifiedLauncherFixture.ChatModel = 'other-chat:1'
		$global:VerifiedLauncherFixture.EmbeddingModel = 'other-embed:2'
		& $launcher -Service Web -ChatModel 'other-chat:1' -EmbeddingModel 'other-embed:2' | Out-Null
		$arguments = Get-Content -Raw $env:LOCALRAG_TEST_ARG_FILE
		$arguments | Should Match '--Llm:ModelId=other-chat:1'
		$arguments | Should Match '--Llm:EmbeddingModelId=other-embed:2'
		Assert-MockCalled Invoke-RestMethod -Scope It -Times 1 -Exactly -ParameterFilter { $Uri -like '*/api/generate' -and ($Body | ConvertFrom-Json).model -eq 'other-chat:1' }
		Assert-MockCalled Invoke-RestMethod -Scope It -Times 1 -Exactly -ParameterFilter { $Uri -like '*/api/embed' -and ($Body | ConvertFrom-Json).model -eq 'other-embed:2' }
	}

	It 'does not start if the model server cannot be reached' {
		$global:VerifiedLauncherFixture.Offline = $true
		{ & $launcher -Service Web } | Should Throw 'Model server unavailable.'
		Test-Path $env:LOCALRAG_TEST_ARG_FILE | Should Be $false
	}

	It 'does not launch either service after a GPU residency failure' {
		$global:VerifiedLauncherFixture.EmbeddingVram = 0
		{ & $launcher -Service Web } | Should Throw "Model 'nomic-embed-text' is running without GPU memory; GPU execution is required."
		Test-Path $env:LOCALRAG_TEST_ARG_FILE | Should Be $false
	}

	It 'does not launch the worker after a GPU residency failure' {
		$global:VerifiedLauncherFixture.ChatVram = 0
		{ & $launcher -Service Worker } | Should Throw "Model 'qwen3:8b' is running without GPU memory; GPU execution is required."
		Test-Path $env:LOCALRAG_TEST_ARG_FILE | Should Be $false
	}

	It 'surfaces an application process failure' {
		$env:LOCALRAG_TEST_EXIT_CODE = '7'
		{ & $launcher -Service Web } | Should Throw 'The Web process exited with code 7.'
	}
}
