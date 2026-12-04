$script = Join-Path (Split-Path $PSScriptRoot -Parent) '002-start-localrag.ps1'

Describe 'Compose worker readiness' {
	. $script
	function docker { }
	BeforeEach {
		$global:WorkerHealth = 'healthy'
		$global:LASTEXITCODE = 0
	}
	Mock docker { $global:LASTEXITCODE = 0; $global:WorkerHealth }

	It 'accepts a healthy worker' {
		{ Wait-ForWorkerHealth } | Should Not Throw
	}

	It 'reports an unhealthy worker instead of claiming readiness' {
		$global:WorkerHealth = 'unhealthy'
		{ Wait-ForWorkerHealth } | Should Throw 'ingestion worker is unhealthy'
	}

	It 'reports an exited worker' {
		$global:WorkerHealth = 'exited'
		{ Wait-ForWorkerHealth } | Should Throw 'ingestion worker exited'
	}
}
