$script = Join-Path (Split-Path $PSScriptRoot -Parent) '005-start-adventureworks.ps1'

Describe 'AdventureWorks rerun' {
	function docker { }
	BeforeEach {
		$global:DockerCalls = @()
		$global:LASTEXITCODE = 0
	}
	Mock Test-Path { $true } -ParameterFilter { $Path -like '*_password' }
	Mock Get-Content { 'Aa9test' } -ParameterFilter { $Path -like '*_password' }
	Mock Invoke-WebRequest { throw 'Unexpected backup download' }
	Mock docker {
		$global:DockerCalls += ,@($args)
		$global:LASTEXITCODE = 0
		if ($args[0] -eq 'container') { return 'running' }
		if (($args -join ' ') -match 'SELECT CASE WHEN DB_ID') { return '1' }
	}

	It 'does not download or copy a backup when the database already exists' {
		& $script -AcceptEula
		Assert-MockCalled Invoke-WebRequest -Exactly 0
		$backupCopies = @($global:DockerCalls | Where-Object { $_[0] -eq 'cp' -and $_[1] -like '*AdventureWorks2022.bak' })
		$backupCopies.Count | Should Be 0
	}
}
