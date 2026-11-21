$launcher = Join-Path (Split-Path $PSScriptRoot -Parent) 'docker\start-ollama-gpu.ps1'
$modelsPath = $env:LOCALRAG_OLLAMA_GPU_TEST_MODELS
$testPort = 21439

Describe 'GPU Ollama launcher with real local models' {
	It 'cleans up its server when a configured model is missing' -Skip:([string]::IsNullOrWhiteSpace($modelsPath)) {
		$existing = @(Get-NetTCPConnection -LocalPort $testPort -State Listen -ErrorAction SilentlyContinue)
		$existing.Count | Should Be 0
		{ & $launcher -ModelsPath $modelsPath -Port $testPort -ChatModel 'localrag-nonexistent-gpu-test:never' -TimeoutSeconds 60 } | Should Throw
		@(Get-NetTCPConnection -LocalPort $testPort -State Listen -ErrorAction SilentlyContinue).Count | Should Be 0
	}

	It 'rejects CPU fallback and cleans up its server' -Skip:([string]::IsNullOrWhiteSpace($modelsPath)) {
		$existing = @(Get-NetTCPConnection -LocalPort $testPort -State Listen -ErrorAction SilentlyContinue)
		$existing.Count | Should Be 0
		$previous = $env:GGML_VK_VISIBLE_DEVICES
		try {
			$env:GGML_VK_VISIBLE_DEVICES = '-1'
			{ & $launcher -ModelsPath $modelsPath -Port $testPort -TimeoutSeconds 120 } | Should Throw "Model 'qwen3:8b' is running without GPU memory; GPU execution is required."
		}
		finally {
			$env:GGML_VK_VISIBLE_DEVICES = $previous
		}
		@(Get-NetTCPConnection -LocalPort $testPort -State Listen -ErrorAction SilentlyContinue).Count | Should Be 0
	}
}
