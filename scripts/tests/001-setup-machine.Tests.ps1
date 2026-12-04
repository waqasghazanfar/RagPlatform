$scriptsDirectory = Split-Path $PSScriptRoot -Parent
$repositoryRoot = Split-Path $scriptsDirectory -Parent
$setupScript = Join-Path $scriptsDirectory '001-setup-machine.ps1'
$shellScript = Join-Path $scriptsDirectory '001-setup-machine.sh'

Describe 'setup-machine options' {
	. $setupScript

	It 'uses Compose mode and a container Ollama by default' {
		$options = New-SetupOptions -Os Windows -Architecture X64 -RepositoryRoot $repositoryRoot
		$options.Mode | Should Be 'Compose'
		$options.OllamaMode | Should Be 'Container'
		$options.WebPort | Should Be 5000
	}

	It 'uses a native Ollama on macOS in Test mode only' {
		(New-SetupOptions -Os macOS -Architecture Arm64 -RepositoryRoot $repositoryRoot -TestMode).OllamaMode | Should Be 'Native'
		(New-SetupOptions -Os macOS -Architecture Arm64 -RepositoryRoot $repositoryRoot).OllamaMode | Should Be 'Container'
		(New-SetupOptions -Os Windows -Architecture X64 -RepositoryRoot $repositoryRoot -TestMode).OllamaMode | Should Be 'Container'
		(New-SetupOptions -Os Linux -Architecture X64 -RepositoryRoot $repositoryRoot -TestMode -OllamaChoice Native).OllamaMode | Should Be 'Native'
	}

	It 'moves the web port off 5000 on macOS unless one is requested' {
		(New-SetupOptions -Os macOS -Architecture Arm64 -RepositoryRoot $repositoryRoot -TestMode).WebPort | Should Be 5001
		(New-SetupOptions -Os macOS -Architecture Arm64 -RepositoryRoot $repositoryRoot -TestMode -WebPort 5055).WebPort | Should Be 5055
	}

	It 'requires the SQL Server EULA in Test mode' {
		$options = New-SetupOptions -Os Linux -Architecture X64 -RepositoryRoot $repositoryRoot -TestMode
		{ Assert-SetupOptions $options } | Should Throw 'requires accepting its EULA'
		$accepted = New-SetupOptions -Os Linux -Architecture X64 -RepositoryRoot $repositoryRoot -TestMode -AcceptSqlEula
		{ Assert-SetupOptions $accepted } | Should Not Throw
	}

	It 'rejects a native Ollama in Compose mode' {
		$options = New-SetupOptions -Os Windows -Architecture X64 -RepositoryRoot $repositoryRoot -OllamaChoice Native
		{ Assert-SetupOptions $options } | Should Throw 'Native Ollama'
	}
}

Describe 'setup-machine helpers' {
	. $setupScript

	It 'reads a value from an env file without matching other keys' {
		$path = Join-Path $TestDrive '.env'
		Set-Content -Path $path -Value "QDRANT_API_KEY_OLD=wrong`nQDRANT_API_KEY=abc123`nOTHER=1"
		Get-EnvFileValue $path 'QDRANT_API_KEY' | Should Be 'abc123'
		Get-EnvFileValue $path 'MISSING' | Should BeNullOrEmpty
		Get-EnvFileValue (Join-Path $TestDrive 'absent.env') 'QDRANT_API_KEY' | Should BeNullOrEmpty
	}

	It 'reports a port that is already listening as not free' {
		$listener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0)
		$listener.Start()
		try {
			$port = $listener.LocalEndpoint.Port
			Test-PortFree $port | Should Be $false
		}
		finally { $listener.Stop() }
		Test-PortFree $port | Should Be $true
	}

	It 'times out when the condition never becomes true' {
		{ Wait-Until -Condition { $false } -Description 'nothing' -TimeoutSeconds 1 -IntervalSeconds 1 } | Should Throw 'Timed out after 1 seconds waiting for nothing'
	}

	It 'passes environment variables to an action and restores them afterwards' {
		$env:LOCALRAG_TEST_VARIABLE = 'before'
		$inside = Invoke-WithEnvironment @{ LOCALRAG_TEST_VARIABLE = 'during'; LOCALRAG_TEST_NEW = 'new' } { "$env:LOCALRAG_TEST_VARIABLE/$env:LOCALRAG_TEST_NEW" }
		$inside | Should Be 'during/new'
		$env:LOCALRAG_TEST_VARIABLE | Should Be 'before'
		$env:LOCALRAG_TEST_NEW | Should BeNullOrEmpty
		Remove-Item Env:\LOCALRAG_TEST_VARIABLE
	}

	It 'lets an environment action see the caller variables with the same names as the helper locals' {
		function Get-SeenName {
			param([string] $Name)
			Invoke-WithEnvironment @{ LOCALRAG_TEST_FIRST = '1'; LOCALRAG_TEST_LAST = '2' } { $Name }
		}
		Get-SeenName 'worker' | Should Be 'worker'
	}

	It 'does not stop a process that is not a LocalRag host process and removes the stale pid file' {
		$options = New-SetupOptions -Os Windows -Architecture X64 -RepositoryRoot $TestDrive
		New-Item -ItemType Directory -Force -Path $options.RunDirectory | Out-Null
		Set-Content -Path (Join-Path $options.RunDirectory 'web.pid') -Value $PID
		Test-HostProcessRunning $options 'web' | Should Be $false
		Stop-HostProcess $options 'web'
		Test-Path (Join-Path $options.RunDirectory 'web.pid') | Should Be $false
		$null -ne (Get-Process -Id $PID -ErrorAction SilentlyContinue) | Should Be $true
	}

	It 'waits for the started process without relying on its executable name' {
		$options = New-SetupOptions -Os macOS -Architecture Arm64 -RepositoryRoot $TestDrive
		$global:SetupEndpointChecks = 0
		Mock Test-Endpoint { $global:SetupEndpointChecks++; return $global:SetupEndpointChecks -gt 1 }
		Mock Start-Sleep {}
		Mock Test-HostProcessRunning { $false }
		try {
			Wait-HostProcessReady $options 'web' 'http://127.0.0.1:5001/health/ready' ([System.Diagnostics.Process]::GetCurrentProcess()) 5
			$global:SetupEndpointChecks | Should Be 2
		}
		finally { Remove-Variable SetupEndpointChecks -Scope Global -ErrorAction SilentlyContinue }
	}

	It 'reports a started process that has exited even if its endpoint responds' {
		$options = New-SetupOptions -Os macOS -Architecture Arm64 -RepositoryRoot $TestDrive
		$process = Start-Process -FilePath (Get-Process -Id $PID).Path -ArgumentList '-NoProfile', '-Command', 'exit' -PassThru -Wait
		Mock Test-Endpoint { $true }
		{ Wait-HostProcessReady $options 'web' 'http://127.0.0.1:5001/health/ready' $process 5 } | Should Throw 'web stopped during startup'
	}

	It 'starts macOS and Linux host processes through nohup and Windows ones hidden' {
		Mock Start-Process { [pscustomobject] @{ Id = 4242 } }
		$unix = New-SetupOptions -Os Linux -Architecture X64 -RepositoryRoot $TestDrive
		Start-HostProcess $unix 'web' '/usr/bin/dotnet' @('/srv/with space/Web.dll') $TestDrive | Out-Null
		Assert-MockCalled Start-Process -Exactly 1 -ParameterFilter { $FilePath -eq 'nohup' -and $ArgumentList[0] -eq '/usr/bin/dotnet' -and $ArgumentList[1] -eq '"/srv/with space/Web.dll"' -and -not $WindowStyle }
		(Get-Content -Path (Join-Path $unix.RunDirectory 'web.pid') -Raw).Trim() | Should Be '4242'
		$windows = New-SetupOptions -Os Windows -Architecture X64 -RepositoryRoot $TestDrive
		Start-HostProcess $windows 'worker' 'C:\dotnet\dotnet.exe' @('Worker.dll') $TestDrive | Out-Null
		Assert-MockCalled Start-Process -Exactly 1 -ParameterFilter { $FilePath -eq 'C:\dotnet\dotnet.exe' -and $WindowStyle -eq 'Hidden' }
	}

	It 'rejects a download whose SHA-256 does not match and deletes it' {
		$file = Join-Path $TestDrive 'download.bin'
		Set-Content -Path $file -Value 'content'
		{ Assert-FileHash $file ('0' * 64) } | Should Throw 'SHA-256 mismatch'
		Test-Path $file | Should Be $false
	}
}

Describe 'setup-machine plan' {
	. $setupScript

	function Get-Plan($options) {
		@(Invoke-Setup $options | ForEach-Object { "$_" })
	}

	BeforeEach {
		$global:SetupMachineState = @{ Docker = $true; DockerReady = $true; DotNet = $true; NativeOllama = $true; OllamaRunning = $true; PermissionDenied = $false }
	}

	AfterEach {
		Remove-Variable SetupMachineState -Scope Global -ErrorAction SilentlyContinue
	}

	Mock Update-SessionPath {}
	Mock Initialize-NativeTesseract {}
	Mock Add-ToPath {}
	Mock Test-CommandAvailable { $global:SetupMachineState.Docker } -ParameterFilter { $Name -eq 'docker' }
	Mock Test-DockerReady { $global:SetupMachineState.DockerReady }
	Mock Test-DockerContainerRunning { $false }
	Mock Test-DockerPermissionDenied { $global:SetupMachineState.PermissionDenied }
	Mock Test-DotNetSdk { $global:SetupMachineState.DotNet }
	Mock Add-UserDotNetToPath { $false }
	Mock Get-OllamaCliPath { if ($global:SetupMachineState.NativeOllama) { '/usr/local/bin/ollama' } else { $null } }
	Mock Test-Endpoint { $global:SetupMachineState.OllamaRunning }
	Mock Test-PortFree { $true }
	Mock Test-HostProcessRunning { $false }

	It 'installs Docker on a bare Windows machine in Compose mode' {
		$global:SetupMachineState.Docker = $false
		$global:SetupMachineState.DockerReady = $false
		$plan = Get-Plan (New-SetupOptions -Os Windows -Architecture X64 -RepositoryRoot $repositoryRoot -DryRun)
		$text = $plan -join "`n"
		$text | Should Match 'Install Docker'
		$text | Should Match 'Start Docker and wait'
		$text | Should Match '002-start-localrag.ps1\)'
		$text | Should Not Match '\.NET'
		$text | Should Not Match 'SQL Server'
		$plan[-1] | Should Be 'Dry run complete.'
	}

	It 'plans nothing to install when everything is present' {
		$plan = Get-Plan (New-SetupOptions -Os Linux -Architecture X64 -RepositoryRoot $repositoryRoot -TestMode -AcceptSqlEula -DryRun)
		$text = $plan -join "`n"
		$text | Should Not Match 'Install '
		$text | Should Not Match 'Start Docker'
	}

	It 'orders the Test mode steps from infrastructure to the applications' {
		$plan = Get-Plan (New-SetupOptions -Os Linux -Architecture X64 -RepositoryRoot $repositoryRoot -TestMode -AcceptSqlEula -DryRun)
		$steps = @($plan | Where-Object { $_ -match '^\[dry-run\]' })
		$steps.Count | Should Be 7
		$steps[0] | Should Match '002-start-localrag.ps1 -InfrastructureOnly'
		$steps[1] | Should Match '004-start-dev-postgres.ps1'
		$steps[2] | Should Match '005-start-adventureworks.ps1'
		$steps[3] | Should Match 'dotnet build'
		$steps[4] | Should Match 'worker --init'
		$steps[5] | Should Match 'ingestion worker on http://127.0.0.1:5081'
		$steps[6] | Should Match 'web app on http://127.0.0.1:5000'
	}

	It 'installs the .NET SDK for the current user only when it is missing' {
		$global:SetupMachineState.DotNet = $false
		$plan = Get-Plan (New-SetupOptions -Os Linux -Architecture X64 -RepositoryRoot $repositoryRoot -TestMode -AcceptSqlEula -DryRun)
		($plan -join "`n") | Should Match 'Install the \.NET SDK 10\.0 for the current user'
	}

	It 'uses the amd64 SQL Server image and Rosetta guidance on Apple silicon' {
		$plan = Get-Plan (New-SetupOptions -Os macOS -Architecture Arm64 -RepositoryRoot $repositoryRoot -TestMode -AcceptSqlEula -DryRun)
		$text = $plan -join "`n"
		$text | Should Match 'linux/amd64 emulation'
		$text | Should Match 'Use Rosetta'
		$text | Should Match '002-start-localrag.ps1 -InfrastructureOnly -NativeOllama'
	}

	It 'installs and starts a native Ollama on macOS when it is missing' {
		$global:SetupMachineState.NativeOllama = $false
		$global:SetupMachineState.OllamaRunning = $false
		$plan = Get-Plan (New-SetupOptions -Os macOS -Architecture Arm64 -RepositoryRoot $repositoryRoot -TestMode -AcceptSqlEula -DryRun)
		$text = $plan -join "`n"
		$text | Should Match 'Install Ollama 0\.40\.16 for the current user'
		$text | Should Match 'Start the native Ollama server'
	}

	It 'asks Windows and Linux users to install a native Ollama themselves' {
		$global:SetupMachineState.NativeOllama = $false
		$options = New-SetupOptions -Os Windows -Architecture X64 -RepositoryRoot $repositoryRoot -TestMode -AcceptSqlEula -OllamaChoice Native -DryRun
		{ Invoke-Setup $options } | Should Throw 'https://ollama.com/download'
	}

	It 'warns that Docker on macOS runs the Ollama container on the CPU' {
		$plan = Get-Plan (New-SetupOptions -Os macOS -Architecture X64 -RepositoryRoot $repositoryRoot -DryRun)
		($plan -join "`n") | Should Match 'CPU and is slow'
	}

	It 'stops with -SkipInstall instead of installing a missing prerequisite' {
		$global:SetupMachineState.Docker = $false
		$global:SetupMachineState.DockerReady = $false
		$options = New-SetupOptions -Os Windows -Architecture X64 -RepositoryRoot $repositoryRoot -SkipInstall -DryRun
		{ Invoke-Setup $options } | Should Throw 'Docker is required but was not found, and -SkipInstall was specified.'
	}

	It 'tells a Linux user without docker group access how to fix it' {
		$global:SetupMachineState.DockerReady = $false
		$global:SetupMachineState.PermissionDenied = $true
		$options = New-SetupOptions -Os Linux -Architecture X64 -RepositoryRoot $repositoryRoot -DryRun
		{ Invoke-Setup $options } | Should Throw 'usermod -aG docker'
	}
}

Describe 'setup-machine model reuse' {
	. $setupScript

	function docker { }
	BeforeEach {
		$global:PreviousOllamaModels = $env:OLLAMA_MODELS
		$env:OLLAMA_MODELS = Join-Path $TestDrive ([guid]::NewGuid().ToString('N'))
		$global:SourceBlob = Join-Path $TestDrive 'source-blob'
		Set-Content -LiteralPath $global:SourceBlob -Value 'model data' -NoNewline
		$global:SourceBlobHash = (Get-FileHash $global:SourceBlob -Algorithm SHA256).Hash.ToLowerInvariant()
		$global:SourcePinnedManifest = Join-Path $TestDrive 'source-pinned-manifest'
		Set-Content -LiteralPath $global:SourcePinnedManifest -NoNewline -Value "{`"config`":{`"digest`":`"sha256:$global:SourceBlobHash`"},`"layers`":[]}"
		$global:SourceManifestHash = (Get-FileHash $global:SourcePinnedManifest -Algorithm SHA256).Hash.ToLowerInvariant()
		$global:SourceManifest = Join-Path $TestDrive 'source-manifest'
		Set-Content -LiteralPath $global:SourceManifest -NoNewline -Value "{`"config`":{`"digest`":`"sha256:$global:SourceBlobHash`"},`"layers`":[{`"mediaType`":`"application/vnd.docker.distribution.manifest.v2+json`",`"digest`":`"sha256:$global:SourceManifestHash`"}]}"
		$global:BlobCopies = 0
		$global:ManifestCopies = 0
	}
	AfterEach {
		$env:OLLAMA_MODELS = $global:PreviousOllamaModels
	}
	Mock Test-NativeSucceeds { $true }
	Mock Get-PinnedOllamaModels { [ordered] @{ 'test:latest' = $global:SourceManifestHash } }
	Mock docker {
		Copy-Item -LiteralPath $global:SourceManifest -Destination $args[2]
		$global:ManifestCopies++
		$global:LASTEXITCODE = 0
	}
	Mock Invoke-Native {
		$source = $global:SourceBlob
		if ($Arguments[1] -like "*sha256-$global:SourceManifestHash") { $source = $global:SourcePinnedManifest }
		Copy-Item -LiteralPath $source -Destination $Arguments[2]
		$global:BlobCopies++
	}

	It 'imports verified container models once and reuses them on rerun' {
		$options = New-SetupOptions -Os macOS -Architecture Arm64 -RepositoryRoot $TestDrive
		Import-ContainerOllamaModels $options
		Import-ContainerOllamaModels $options
		$global:ManifestCopies | Should Be 1
		$global:BlobCopies | Should Be 2
		$target = Join-Path $env:OLLAMA_MODELS 'manifests/registry.ollama.ai/library/test/latest'
		(Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash.ToLowerInvariant() | Should Be $global:SourceManifestHash
	}

	It 'does not overwrite a corrupt existing native blob' {
		$blobDirectory = Join-Path $env:OLLAMA_MODELS 'blobs'
		New-Item -ItemType Directory -Force -Path $blobDirectory | Out-Null
		$blob = Join-Path $blobDirectory "sha256-$global:SourceBlobHash"
		Set-Content -LiteralPath $blob -Value 'wrong' -NoNewline
		$options = New-SetupOptions -Os macOS -Architecture Arm64 -RepositoryRoot $TestDrive
		{ Import-ContainerOllamaModels $options } | Should Throw 'invalid checksum'
		(Get-Content -LiteralPath $blob -Raw) | Should Be 'wrong'
		$global:BlobCopies | Should Be 0
	}

	It 'normalizes a verified existing native manifest without pulling it' {
		$target = Join-Path $env:OLLAMA_MODELS 'manifests/registry.ollama.ai/library/test/latest'
		$blobDirectory = Join-Path $env:OLLAMA_MODELS 'blobs'
		New-Item -ItemType Directory -Force -Path (Split-Path -Parent $target), $blobDirectory | Out-Null
		Copy-Item $global:SourceManifest $target
		Copy-Item $global:SourceBlob (Join-Path $blobDirectory "sha256-$global:SourceBlobHash")
		Copy-Item $global:SourcePinnedManifest (Join-Path $blobDirectory "sha256-$global:SourceManifestHash")
		$options = New-SetupOptions -Os macOS -Architecture Arm64 -RepositoryRoot $TestDrive
		Import-ContainerOllamaModels $options
		(Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash.ToLowerInvariant() | Should Be $global:SourceManifestHash
		$global:ManifestCopies | Should Be 0
		$global:BlobCopies | Should Be 0
	}

	It 'uses the latest manifest when a model name has no tag' {
		Mock Get-PinnedOllamaModels { [ordered] @{ 'test' = $global:SourceManifestHash } }
		$options = New-SetupOptions -Os macOS -Architecture Arm64 -RepositoryRoot $TestDrive
		Import-ContainerOllamaModels $options
		Test-Path (Join-Path $env:OLLAMA_MODELS 'manifests/registry.ollama.ai/library/test/latest') | Should Be $true
	}

	It 'imports a directly pinned manifest without a wrapper layer' {
		Copy-Item -LiteralPath $global:SourcePinnedManifest -Destination $global:SourceManifest -Force
		$options = New-SetupOptions -Os macOS -Architecture Arm64 -RepositoryRoot $TestDrive
		Import-ContainerOllamaModels $options
		$target = Join-Path $env:OLLAMA_MODELS 'manifests/registry.ollama.ai/library/test/latest'
		(Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash.ToLowerInvariant() | Should Be $global:SourceManifestHash
		$global:BlobCopies | Should Be 1
	}
}

Describe 'Unix OCR prerequisites' {
	. $setupScript

	Mock Test-NativeSucceeds { $false }
	Mock Test-CommandAvailable { $false }
	Mock Test-Path { $false } -ParameterFilter { $LiteralPath -eq '/opt/homebrew/bin/brew' -or $LiteralPath -eq '/usr/local/bin/brew' }
	Mock Save-Download { throw 'Unexpected download' }

	It 'plans Homebrew and Tesseract without downloading during a dry run' {
		$options = New-SetupOptions -Os macOS -Architecture Arm64 -RepositoryRoot $TestDrive -DryRun
		$output = @(Initialize-NativeTesseract $options) -join "`n"
		$output | Should Match 'Install Homebrew'
		$output | Should Match 'Install native Tesseract'
		Assert-MockCalled Save-Download -Exactly 0
	}

	It 'does not install Homebrew or Tesseract when installation is disabled' {
		$options = New-SetupOptions -Os macOS -Architecture Arm64 -RepositoryRoot $TestDrive -SkipInstall
		{ Initialize-NativeTesseract $options } | Should Throw 'Homebrew is required'
		Assert-MockCalled Save-Download -Exactly 0
	}

	It 'plans the Linux OCR package without installing during a dry run' {
		Mock Test-CommandAvailable { $true } -ParameterFilter { $Name -eq 'apt-get' }
		Mock Invoke-Privileged { throw 'Unexpected installation' }
		$options = New-SetupOptions -Os Linux -Architecture X64 -RepositoryRoot $TestDrive -DryRun
		(Initialize-NativeTesseract $options) | Should Match 'Install native Tesseract for Linux OCR with apt'
		Assert-MockCalled Invoke-Privileged -Exactly 0
	}

	It 'does not install OCR when Tesseract already runs' {
		Mock Test-NativeSucceeds { $true }
		Mock Invoke-Privileged { throw 'Unexpected installation' }
		$options = New-SetupOptions -Os Linux -Architecture X64 -RepositoryRoot $TestDrive
		Initialize-NativeTesseract $options
		Assert-MockCalled Invoke-Privileged -Exactly 0
	}
}

Describe '001-setup-machine.sh' {
	$bash = @("$env:ProgramFiles\Git\bin\bash.exe", '/bin/bash') | Where-Object { Test-Path $_ } | Select-Object -First 1

	It 'is valid shell syntax' -Skip:(-not $bash) {
		& $bash -n ($shellScript -replace '\\', '/')
		$LASTEXITCODE | Should Be 0
	}

	It 'uses LF line endings so the shebang works' {
		(Get-Content -Path $shellScript -Raw).Contains("`r") | Should Be $false
	}
}
