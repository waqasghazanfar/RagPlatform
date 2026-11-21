$verificationScript = Join-Path (Split-Path $PSScriptRoot -Parent) 'docker\verify-ollama-device.ps1'

Describe 'Ollama device verification' {
	BeforeEach {
		$global:GpuVerificationFixture = @{
			ChatVram = 800
			EmbeddingVram = 200
			ChatTokens = 2
			EmbeddingVectors = ,@(0.1, 0.2)
			OmitChatModel = $false
			OmitVram = $false
		}
		Mock Invoke-RestMethod {
			param($Uri, $Method, $ContentType, $Body, $TimeoutSec)
			if ($Uri -like '*/api/generate') {
				return @{ eval_count = $global:GpuVerificationFixture.ChatTokens }
			}
			if ($Uri -like '*/api/embed') {
				return @{ embeddings = $global:GpuVerificationFixture.EmbeddingVectors }
			}
			if ($Uri -like '*/api/ps') {
				$models = @()
				if (-not $global:GpuVerificationFixture.OmitChatModel) {
					$chat = @{ name = 'qwen3:8b'; size = 1000 }
					if (-not $global:GpuVerificationFixture.OmitVram) { $chat.size_vram = $global:GpuVerificationFixture.ChatVram }
					$models += [pscustomobject] $chat
				}
				$models += [pscustomobject] @{ name = 'nomic-embed-text:latest'; size = 300; size_vram = $global:GpuVerificationFixture.EmbeddingVram }
				return @{ models = $models }
			}
			throw "Unexpected URL: $Uri"
		}
	}

	AfterEach {
		Remove-Variable GpuVerificationFixture -Scope Global -ErrorAction SilentlyContinue
	}

	It 'accepts GPU-resident chat and embedding models' {
		$output = @(& $verificationScript -ExpectedDevice Gpu)
		$output.Count | Should Be 2
		$output[0] | Should Be 'Verified qwen3:8b: GPU memory 800 bytes, model memory 1000 bytes.'
		$output[1] | Should Be 'Verified nomic-embed-text: GPU memory 200 bytes, model memory 300 bytes.'
		Assert-MockCalled Invoke-RestMethod -Times 4 -Exactly -Scope It
	}

	It 'accepts CPU-only models when CPU is expected' {
		$global:GpuVerificationFixture.ChatVram = 0
		$global:GpuVerificationFixture.EmbeddingVram = 0
		$output = @(& $verificationScript -ExpectedDevice Cpu)
		$output.Count | Should Be 2
		$output[0] | Should Be 'Verified qwen3:8b: GPU memory 0 bytes, model memory 1000 bytes.'
		$output[1] | Should Be 'Verified nomic-embed-text: GPU memory 0 bytes, model memory 300 bytes.'
	}

	It 'rejects CPU chat when GPU is required' {
		$global:GpuVerificationFixture.ChatVram = 0
		{ & $verificationScript -ExpectedDevice Gpu } | Should Throw "Model 'qwen3:8b' is running without GPU memory; GPU execution is required."
	}

	It 'rejects CPU embeddings when GPU is required' {
		$global:GpuVerificationFixture.EmbeddingVram = 0
		{ & $verificationScript -ExpectedDevice Gpu } | Should Throw "Model 'nomic-embed-text' is running without GPU memory; GPU execution is required."
	}

	It 'rejects GPU use when CPU is expected' {
		{ & $verificationScript -ExpectedDevice Cpu } | Should Throw "Model 'qwen3:8b' reported GPU memory, but CPU execution was expected."
	}

	It 'rejects a missing loaded model' {
		$global:GpuVerificationFixture.OmitChatModel = $true
		{ & $verificationScript -ExpectedDevice Gpu } | Should Throw "Expected exactly one loaded model matching 'qwen3:8b'; found 0."
	}

	It 'rejects missing GPU memory telemetry' {
		$global:GpuVerificationFixture.OmitVram = $true
		{ & $verificationScript -ExpectedDevice Gpu } | Should Throw "Model 'qwen3:8b' did not report valid size and GPU memory values."
	}

	It 'rejects invalid GPU memory telemetry' {
		$global:GpuVerificationFixture.ChatVram = 1001
		{ & $verificationScript -ExpectedDevice Gpu } | Should Throw "Model 'qwen3:8b' did not report valid size and GPU memory values."
	}

	It 'rejects a chat response without generated tokens' {
		$global:GpuVerificationFixture.ChatTokens = 0
		{ & $verificationScript -ExpectedDevice Gpu } | Should Throw "Chat model 'qwen3:8b' did not generate any tokens."
	}

	It 'rejects an empty embedding' {
		$global:GpuVerificationFixture.EmbeddingVectors = ,@()
		{ & $verificationScript -ExpectedDevice Gpu } | Should Throw "Embedding model 'nomic-embed-text' did not return one non-empty embedding."
	}

	It 'rejects a server URL with credentials' {
		{ & $verificationScript -ExpectedDevice Gpu -Endpoint 'http://user:password@localhost:11434' } | Should Throw 'Endpoint must be an absolute HTTP(S) server origin without credentials, path, query, or fragment.'
		Assert-MockCalled Invoke-RestMethod -Times 0 -Scope It
	}
}
