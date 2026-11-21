$launcher = Join-Path (Split-Path $PSScriptRoot -Parent) 'docker\start-ollama-gpu.ps1'

Describe 'GPU Ollama launcher validation' {
	It 'rejects a missing model directory before starting a process' {
		$missing = Join-Path $TestDrive 'missing-models'
		{ & $launcher -ModelsPath $missing } | Should Throw 'ModelsPath must identify an existing Ollama model directory.'
	}

	It 'rejects an invalid port' {
		{ & $launcher -ModelsPath $TestDrive -Port 0 } | Should Throw
	}
}
