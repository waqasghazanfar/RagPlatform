<#
.SYNOPSIS
Sets up a new Windows, macOS or Ubuntu/Debian machine for LocalRag and starts it.

.DESCRIPTION
Checks the prerequisites, installs what is missing, downloads and verifies the pinned models and starts
LocalRag in one of two modes. Every step is idempotent, so the script can be run again.

Compose mode (default) needs only Docker. Qdrant, Ollama, PostgreSQL, the web app and the worker run as
containers (http://127.0.0.1:8080). No SQL Server is connected; add one on the Admin page.

Test mode (-Test) is the AdventureWorks profile. Qdrant, a PostgreSQL container and a SQL Server 2022
Developer container with AdventureWorks2022 run in Docker; the web app and worker run on the host
(ASPNETCORE_ENVIRONMENT=AdventureWorks), so the .NET 10 SDK is needed and is installed for the current
user when missing. Requires -AcceptSqlEula.

Ollama runs in a container, except on macOS in Test mode, where a pinned native build is installed for
the current user so that the Apple GPU (Metal) is used. -Ollama Native on Windows or Linux uses an Ollama
that you installed yourself.

Administrator rights are needed only to install Docker (Docker Desktop on Windows and macOS, Docker
Engine on Linux). LocalRag has no sign-in and every port is bound to 127.0.0.1: keep the machine on a
trusted network and do not load protected data.

.PARAMETER Test
Start the AdventureWorks test profile (SQL Server container plus host-run web app and worker).

.PARAMETER AcceptSqlEula
Accept the SQL Server Developer edition EULA (https://go.microsoft.com/fwlink/?linkid=857698). Required by -Test.

.PARAMETER Ollama
Auto (default), Container or Native. Auto means Native on macOS in Test mode and Container otherwise.

.PARAMETER WebPort
Port of the host-run web app in Test mode. Default 5000 (5001 on macOS, where AirPlay Receiver uses 5000).

.PARAMETER SkipInstall
Never install anything; stop with a message when a prerequisite is missing.

.PARAMETER DryRun
Print the steps that would run without changing the machine.

.PARAMETER Stop
Stop the host processes started by this script and the LocalRag containers. Data and secrets are kept.

.EXAMPLE
.\scripts\001-setup-machine.ps1

.EXAMPLE
.\scripts\001-setup-machine.ps1 -Test -AcceptSqlEula

.EXAMPLE
.\scripts\001-setup-machine.ps1 -Test -AcceptSqlEula -DryRun

.EXAMPLE
.\scripts\001-setup-machine.ps1 -Stop
#>
[CmdletBinding()]
param(
	[switch] $Test,
	[switch] $AcceptSqlEula,
	[ValidateSet('Auto', 'Container', 'Native')]
	[string] $Ollama = 'Auto',
	[ValidateRange(0, 65535)]
	[int] $WebPort = 0,
	[switch] $SkipInstall,
	[switch] $DryRun,
	[switch] $Stop
)

function Get-HostOs {
	if ($env:OS -eq 'Windows_NT') { return 'Windows' }
	if (Get-Variable -Name IsMacOS -ValueOnly -ErrorAction SilentlyContinue) { return 'macOS' }
	return 'Linux'
}

function Get-HostArchitecture {
	try { return [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString() }
	catch {
		if ($env:PROCESSOR_ARCHITECTURE -eq 'ARM64') { return 'Arm64' }
		return 'X64'
	}
}

function New-SetupOptions {
	param(
		[Parameter(Mandatory)] [string] $Os,
		[Parameter(Mandatory)] [string] $Architecture,
		[Parameter(Mandatory)] [string] $RepositoryRoot,
		[switch] $TestMode,
		[switch] $AcceptSqlEula,
		[string] $OllamaChoice = 'Auto',
		[int] $WebPort = 0,
		[switch] $SkipInstall,
		[switch] $DryRun
	)

	$mode = 'Compose'
	if ($TestMode) { $mode = 'Test' }
	$ollamaMode = $OllamaChoice
	if ($ollamaMode -eq 'Auto') {
		$ollamaMode = 'Container'
		if ($TestMode -and $Os -eq 'macOS') { $ollamaMode = 'Native' }
	}
	$port = $WebPort
	if ($port -eq 0) {
		$port = 5000
		if ($Os -eq 'macOS') { $port = 5001 }
	}
	$dockerDirectory = Join-Path $RepositoryRoot 'docker'
	$cacheDirectory = Join-Path $dockerDirectory '.cache'

	[pscustomobject] @{
		Os = $Os
		Architecture = $Architecture
		Mode = $mode
		OllamaMode = $ollamaMode
		WebPort = $port
		AcceptSqlEula = [bool] $AcceptSqlEula
		SkipInstall = [bool] $SkipInstall
		DryRun = [bool] $DryRun
		RepositoryRoot = $RepositoryRoot
		ScriptsDirectory = Join-Path $RepositoryRoot 'scripts'
		DockerDirectory = $dockerDirectory
		CacheDirectory = $cacheDirectory
		RunDirectory = Join-Path $cacheDirectory 'run'
		DotNetChannel = '10.0'
		OllamaVersion = '0.40.16'
		OllamaMacArchiveSha256 = '4715531bc49d21337381b193765041e535a9fb4716f84e5d6eccc3a9af1b5303'
	}
}

function Assert-SetupOptions {
	param($Options)

	if (@('Windows', 'macOS', 'Linux') -notcontains $Options.Os) {
		throw "Unsupported operating system '$($Options.Os)'."
	}
	if ($Options.Mode -eq 'Test' -and -not $Options.AcceptSqlEula) {
		throw 'Test mode installs SQL Server 2022 Developer edition, which requires accepting its EULA (https://go.microsoft.com/fwlink/?linkid=857698). Re-run with -AcceptSqlEula.'
	}
	if ($Options.OllamaMode -eq 'Native' -and $Options.Mode -ne 'Test') {
		throw 'Native Ollama listens on loopback only, which the Compose containers cannot reach. Add -Test (host-run apps) or use -Ollama Container.'
	}
}

function Get-CommandPath {
	param([string] $Name)

	$command = Get-Command $Name -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
	if ($command) { return $command.Source }
	return $null
}

function Test-CommandAvailable {
	param([string] $Name)

	return [bool] (Get-CommandPath $Name)
}

function Test-Elevated {
	if ((Get-HostOs) -eq 'Windows') {
		$principal = [Security.Principal.WindowsPrincipal] [Security.Principal.WindowsIdentity]::GetCurrent()
		return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
	}
	return ((& id -u) -eq '0')
}

function Invoke-Native {
	param([Parameter(Mandatory)] [string] $File, [string[]] $Arguments = @())

	& $File @Arguments
	if ($LASTEXITCODE -ne 0) {
		throw "$File failed with exit code $LASTEXITCODE."
	}
}

# Windows PowerShell turns redirected native stderr into terminating errors when ErrorActionPreference is Stop.
function Test-NativeSucceeds {
	param([Parameter(Mandatory)] [string] $File, [string[]] $Arguments = @())

	if (-not (Test-CommandAvailable $File)) { return $false }
	$previous = $ErrorActionPreference
	$ErrorActionPreference = 'Continue'
	try {
		& $File @Arguments *> $null
		return ($LASTEXITCODE -eq 0)
	}
	finally { $ErrorActionPreference = $previous }
}

function Invoke-Privileged {
	param([Parameter(Mandatory)] [string[]] $Command)

	$all = @($Command)
	if (-not (Test-Elevated)) {
		if (-not (Test-CommandAvailable 'sudo')) {
			throw 'This step needs administrator rights, but sudo was not found. Run the script as root.'
		}
		$all = @('sudo') + $all
	}
	Invoke-Native $all[0] @($all | Select-Object -Skip 1)
}

function Wait-Until {
	param(
		[Parameter(Mandatory)] [scriptblock] $Condition,
		[string] $Description = 'the condition',
		[int] $TimeoutSeconds = 120,
		[int] $IntervalSeconds = 2
	)

	$deadline = (Get-Date).AddSeconds($TimeoutSeconds)
	while ($true) {
		if (& $Condition) { return }
		if ((Get-Date) -ge $deadline) {
			throw "Timed out after $TimeoutSeconds seconds waiting for $Description."
		}
		Start-Sleep -Seconds $IntervalSeconds
	}
}

function Test-Endpoint {
	param([string] $Uri)

	try {
		Invoke-WebRequest -Uri $Uri -UseBasicParsing -TimeoutSec 5 | Out-Null
		return $true
	}
	catch { return $false }
}

function Test-PortFree {
	param([int] $Port)

	$listener = $null
	try {
		$listener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, $Port)
		$listener.Start()
		return $true
	}
	catch { return $false }
	finally {
		if ($listener) { $listener.Stop() }
	}
}

function Invoke-Step {
	param($Options, [string] $Description, [scriptblock] $Action)

	if ($Options.DryRun) {
		Write-Output "[dry-run] $Description"
		return
	}
	Write-Output "==> $Description"
	& $Action
}

function Invoke-Install {
	param($Options, [string] $Name, [string] $Description, [scriptblock] $Action)

	if ($Options.SkipInstall) {
		throw "$Name is required but was not found, and -SkipInstall was specified."
	}
	Invoke-Step $Options $Description $Action
}

function Invoke-WithEnvironment {
	param([hashtable] $Variables, [scriptblock] $Action)

	$previous = @{}
	foreach ($variableName in $Variables.Keys) {
		$previous[$variableName] = [Environment]::GetEnvironmentVariable($variableName)
		[Environment]::SetEnvironmentVariable($variableName, [string] $Variables[$variableName])
	}
	try { & $Action }
	finally {
		foreach ($variableName in $previous.Keys) {
			[Environment]::SetEnvironmentVariable($variableName, $previous[$variableName])
		}
	}
}

function Update-SessionPath {
	$registry = @([Environment]::GetEnvironmentVariable('Path', 'Machine'), [Environment]::GetEnvironmentVariable('Path', 'User'))
	$current = @($env:PATH -split ';')
	foreach ($entry in ($registry -join ';') -split ';') {
		if ($entry -and ($current -notcontains $entry)) {
			$env:PATH = "$env:PATH;$entry"
		}
	}
}

function Add-ToPath {
	param([string] $Directory)

	$separator = [IO.Path]::PathSeparator
	if (@($env:PATH -split [regex]::Escape($separator)) -notcontains $Directory) {
		$env:PATH = "$Directory$separator$env:PATH"
	}
}

function Save-Download {
	param([string] $Uri, [string] $Path)

	[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
	New-Item -ItemType Directory -Force -Path (Split-Path -Parent $Path) | Out-Null
	$ProgressPreference = 'SilentlyContinue'
	Invoke-WebRequest -UseBasicParsing -Uri $Uri -OutFile $Path -TimeoutSec 3600
}

function Assert-FileHash {
	param([string] $Path, [string] $Sha256)

	$actual = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
	if ($actual -ne $Sha256) {
		Remove-Item -LiteralPath $Path -Force
		throw "SHA-256 mismatch for $(Split-Path -Leaf $Path). Expected $Sha256; found $actual."
	}
}

function Get-EnvFileValue {
	param([string] $Path, [string] $Name)

	if (-not (Test-Path -LiteralPath $Path)) { return $null }
	foreach ($line in (Get-Content -LiteralPath $Path)) {
		if ($line -match "^\s*$([regex]::Escape($Name))=(.*)$") { return $Matches[1].Trim() }
	}
	return $null
}

function Test-DockerReady {
	return Test-NativeSucceeds 'docker' @('info', '--format', '{{.ServerVersion}}')
}

function Test-DockerPermissionDenied {
	if (-not (Test-CommandAvailable 'docker')) { return $false }
	$previous = $ErrorActionPreference
	$ErrorActionPreference = 'Continue'
	try { return ((& docker info 2>&1 | Out-String) -match 'permission denied') }
	finally { $ErrorActionPreference = $previous }
}

function Test-DockerContainerRunning {
	param([string] $Name)

	$previous = $ErrorActionPreference
	$ErrorActionPreference = 'Continue'
	try {
		$state = & docker inspect --format '{{.State.Running}}' $Name 2>$null
		return ($LASTEXITCODE -eq 0 -and "$state".Trim() -eq 'true')
	}
	finally { $ErrorActionPreference = $previous }
}

function Install-Docker {
	param($Options)

	switch ($Options.Os) {
		'Windows' {
			if (-not (Test-CommandAvailable 'winget')) {
				throw 'winget was not found. Install Docker Desktop from https://www.docker.com/products/docker-desktop and run this script again.'
			}
			if (-not (Test-Elevated)) {
				throw 'Installing Docker Desktop needs an elevated PowerShell (Run as administrator). Run this script elevated, or install Docker Desktop yourself and run it again.'
			}
			Invoke-Native 'winget' @('install', '--exact', '--id', 'Docker.DockerDesktop', '--accept-package-agreements', '--accept-source-agreements')
			Update-SessionPath
		}
		'macOS' {
			if (-not (Test-CommandAvailable 'brew')) {
				throw 'Homebrew was not found. Install Docker Desktop from https://www.docker.com/products/docker-desktop (or Homebrew from https://brew.sh) and run this script again.'
			}
			Invoke-Native 'brew' @('install', '--cask', 'docker-desktop')
		}
		default {
			$installer = Join-Path $Options.CacheDirectory 'get-docker.sh'
			Save-Download 'https://get.docker.com' $installer
			Invoke-Privileged @('sh', $installer)
			$user = (& id -un)
			if ($user -ne 'root') { Invoke-Privileged @('usermod', '-aG', 'docker', $user) }
			throw "Docker Engine was installed. Log out and back in so that the docker group applies to $user (or run: newgrp docker), then run this script again."
		}
	}
}

function Start-DockerDaemon {
	param($Options)

	switch ($Options.Os) {
		'Windows' {
			$desktop = Join-Path (Join-Path (Join-Path $env:ProgramFiles 'Docker') 'Docker') 'Docker Desktop.exe'
			if (-not (Test-Path -LiteralPath $desktop)) {
				throw 'Docker Desktop was not found. Install or repair it, start it, and run this script again.'
			}
			Start-Process -FilePath $desktop | Out-Null
		}
		'macOS' { Invoke-Native 'open' @('-a', 'Docker') }
		default { Invoke-Privileged @('systemctl', 'start', 'docker') }
	}
}

function Initialize-Docker {
	param($Options)

	if (-not (Test-CommandAvailable 'docker')) {
		Invoke-Install $Options 'Docker' 'Install Docker (Docker Desktop on Windows and macOS, Docker Engine on Linux)' { Install-Docker $Options }
	}
	if (-not (Test-DockerReady)) {
		if ($Options.Os -eq 'Linux' -and (Test-DockerPermissionDenied)) {
			throw 'Docker is installed but this user cannot use it. Run: sudo usermod -aG docker $USER, log out and back in (or run: newgrp docker), then run this script again.'
		}
		Invoke-Step $Options 'Start Docker and wait until it answers (finish any first-run prompts in Docker Desktop)' {
			Start-DockerDaemon $Options
			Wait-Until -Description 'Docker to start; finish its first-run prompts, then run this script again' -TimeoutSeconds 300 -IntervalSeconds 3 -Condition { Test-DockerReady }
		}
	}
	if (-not $Options.DryRun -and -not (Test-NativeSucceeds 'docker' @('compose', 'version'))) {
		throw 'Docker Compose v2 ("docker compose") is required. Update Docker Desktop, or install the docker-compose-plugin package.'
	}
}

function Get-DotNetRoot {
	if ((Get-HostOs) -eq 'Windows') { return Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet' }
	return Join-Path ([Environment]::GetFolderPath('UserProfile')) '.dotnet'
}

function Test-DotNetSdk {
	param($Options)

	Push-Location $Options.RepositoryRoot
	try { return Test-NativeSucceeds 'dotnet' @('--version') }
	finally { Pop-Location }
}

function Add-UserDotNetToPath {
	$root = Get-DotNetRoot
	$executable = 'dotnet'
	if ((Get-HostOs) -eq 'Windows') { $executable = 'dotnet.exe' }
	if (-not (Test-Path -LiteralPath (Join-Path $root $executable))) { return $false }
	$env:DOTNET_ROOT = $root
	Add-ToPath $root
	return $true
}

function Install-DotNetSdk {
	param($Options)

	if ($Options.Os -eq 'Windows') {
		$installer = Join-Path $Options.CacheDirectory 'dotnet-install.ps1'
		Save-Download 'https://dot.net/v1/dotnet-install.ps1' $installer
		& $installer -Channel $Options.DotNetChannel
	}
	else {
		$installer = Join-Path $Options.CacheDirectory 'dotnet-install.sh'
		Save-Download 'https://dot.net/v1/dotnet-install.sh' $installer
		Invoke-Native 'bash' @($installer, '--channel', $Options.DotNetChannel)
	}
	if (-not (Add-UserDotNetToPath) -or -not (Test-DotNetSdk $Options)) {
		throw 'The .NET SDK was installed but global.json still finds no usable SDK. Check dotnet --list-sdks.'
	}
}

function Initialize-DotNet {
	param($Options)

	if (Test-DotNetSdk $Options) { return }
	if ((Add-UserDotNetToPath) -and (Test-DotNetSdk $Options)) { return }
	Invoke-Install $Options '.NET 10 SDK' "Install the .NET SDK $($Options.DotNetChannel) for the current user (no administrator rights)" { Install-DotNetSdk $Options }
}

function Get-OllamaInstallDirectory {
	param($Options)

	return Join-Path (Join-Path (Join-Path (Join-Path ([Environment]::GetFolderPath('UserProfile')) '.local') 'share') 'localrag') "ollama-$($Options.OllamaVersion)"
}

function Get-OllamaCliPath {
	param($Options)

	$path = Get-CommandPath 'ollama'
	if ($path) { return $path }
	$bundled = Join-Path (Get-OllamaInstallDirectory $Options) 'Ollama.app/Contents/Resources/ollama'
	if (Test-Path -LiteralPath $bundled) { return $bundled }
	return $null
}

function Install-NativeOllama {
	param($Options)

	$archive = Join-Path $Options.CacheDirectory "Ollama-darwin-$($Options.OllamaVersion).zip"
	Save-Download "https://github.com/ollama/ollama/releases/download/v$($Options.OllamaVersion)/Ollama-darwin.zip" $archive
	Assert-FileHash $archive $Options.OllamaMacArchiveSha256
	$target = Get-OllamaInstallDirectory $Options
	New-Item -ItemType Directory -Force -Path $target | Out-Null
	Invoke-Native 'ditto' @('-x', '-k', $archive, $target)
	Remove-Item -LiteralPath $archive -Force
}

function Get-OllamaServerEnvironment {
	# Same serving defaults as the Ollama service in docker-compose.yml; Ollama's own default context is 4096.
	return @{
		OLLAMA_HOST = '127.0.0.1:11434'
		OLLAMA_CONTEXT_LENGTH = '8192'
		OLLAMA_NUM_PARALLEL = '1'
		OLLAMA_KEEP_ALIVE = '30m'
		OLLAMA_NO_CLOUD = '1'
	}
}

function Get-HostProcessId {
	param($Options, [string] $Name)

	$pidFile = Join-Path $Options.RunDirectory "$Name.pid"
	if (-not (Test-Path -LiteralPath $pidFile)) { return $null }
	$id = 0
	if (-not [int]::TryParse((Get-Content -LiteralPath $pidFile -Raw).Trim(), [ref] $id)) { return $null }
	return $id
}

function Test-HostProcessRunning {
	param($Options, [string] $Name)

	$id = Get-HostProcessId $Options $Name
	if ($null -eq $id) { return $false }
	$process = Get-Process -Id $id -ErrorAction SilentlyContinue
	return [bool] ($process -and (@('dotnet', 'ollama') -contains $process.ProcessName))
}

function Start-HostProcess {
	param($Options, [string] $Name, [string] $FilePath, [string[]] $Arguments, [string] $WorkingDirectory)

	New-Item -ItemType Directory -Force -Path $Options.RunDirectory | Out-Null
	$file = $FilePath
	$argumentList = @($Arguments)
	if ($Options.Os -ne 'Windows') {
		# nohup keeps the process alive when the terminal closes and execs, so its pid stays the real process.
		$file = 'nohup'
		$argumentList = @($FilePath) + $argumentList
	}
	$parameters = @{
		FilePath = $file
		WorkingDirectory = $WorkingDirectory
		RedirectStandardOutput = Join-Path $Options.RunDirectory "$Name.out.log"
		RedirectStandardError = Join-Path $Options.RunDirectory "$Name.err.log"
		PassThru = $true
	}
	if ($argumentList.Count -gt 0) {
		# Start-Process joins the arguments with spaces without quoting them.
		$parameters.ArgumentList = @($argumentList | ForEach-Object { if ($_ -match '\s') { '"' + $_ + '"' } else { $_ } })
	}
	if ($Options.Os -eq 'Windows') { $parameters.WindowStyle = 'Hidden' }
	$process = Start-Process @parameters
	Set-Content -LiteralPath (Join-Path $Options.RunDirectory "$Name.pid") -Value $process.Id -Encoding Ascii
	return $process
}

function Stop-HostProcess {
	param($Options, [string] $Name)

	$id = Get-HostProcessId $Options $Name
	if ($null -eq $id) { return }
	if (Test-HostProcessRunning $Options $Name) {
		Stop-Process -Id $id
		Write-Output "Stopped $Name (process $id)."
	}
	Remove-Item -LiteralPath (Join-Path $Options.RunDirectory "$Name.pid") -Force
}

function Wait-HostProcessReady {
	param($Options, [string] $Name, [string] $Uri, [int] $TimeoutSeconds = 180)

	$log = Join-Path $Options.RunDirectory "$Name.err.log"
	Wait-Until -Description "$Name at $Uri (log: $log)" -TimeoutSeconds $TimeoutSeconds -Condition {
		if (Test-Endpoint $Uri) { return $true }
		if (-not (Test-HostProcessRunning $Options $Name)) {
			throw "The $Name stopped during startup. See $log and the matching .out.log file."
		}
		return $false
	}
}

function Initialize-NativeOllama {
	param($Options)

	$cli = Get-OllamaCliPath $Options
	if (-not $cli) {
		if ($Options.Os -ne 'macOS') {
			throw 'Ollama was not found. Install it from https://ollama.com/download and run this script again, or use -Ollama Container.'
		}
		Invoke-Install $Options 'Ollama' "Install Ollama $($Options.OllamaVersion) for the current user (no administrator rights)" { Install-NativeOllama $Options }
		$cli = Get-OllamaCliPath $Options
		if (-not $cli -and -not $Options.DryRun) {
			throw 'Ollama was installed but its command line tool was not found.'
		}
	}
	if ($cli) { Add-ToPath (Split-Path -Parent $cli) }
	if (Test-Endpoint 'http://127.0.0.1:11434/api/tags') {
		Write-Output 'Using the Ollama server already running on 127.0.0.1:11434. Its context length is not controlled by this script; LocalRag expects 8192 (OLLAMA_CONTEXT_LENGTH).'
		return
	}
	Invoke-Step $Options 'Start the native Ollama server on 127.0.0.1:11434 (context 8192, one parallel request)' {
		Invoke-WithEnvironment (Get-OllamaServerEnvironment) {
			Start-HostProcess $Options 'ollama' $cli @('serve') $Options.RepositoryRoot | Out-Null
		}
		Wait-HostProcessReady $Options 'ollama' 'http://127.0.0.1:11434/api/tags' 60
	}
}

function Write-PlatformNotes {
	param($Options)

	if ($Options.Os -eq 'macOS' -and $Options.OllamaMode -eq 'Container') {
		Write-Output 'Note: Docker on macOS cannot use the Apple GPU, so the Ollama container runs on the CPU and is slow. -Test uses a native Ollama with Metal.'
	}
	if ($Options.Os -eq 'macOS' -and $Options.Architecture -eq 'Arm64' -and $Options.Mode -eq 'Test') {
		Write-Output 'Note: SQL Server is x86-64 only and runs under emulation on Apple silicon. In Docker Desktop, turn on Settings > General > "Use Rosetta for x86_64/amd64 emulation".'
	}
}

function Start-Infrastructure {
	param($Options)

	$launcher = Join-Path $Options.ScriptsDirectory '002-start-localrag.ps1'
	$arguments = @{}
	$description = 'Start Qdrant, Ollama, PostgreSQL, the web app and the worker with Docker Compose, then pull and verify the pinned models (scripts/002-start-localrag.ps1)'
	if ($Options.Mode -eq 'Test') {
		$arguments.InfrastructureOnly = $true
		$description = 'Start Qdrant and Ollama with Docker Compose, then pull and verify the pinned models (scripts/002-start-localrag.ps1 -InfrastructureOnly)'
	}
	if ($Options.OllamaMode -eq 'Native') {
		$arguments.NativeOllama = $true
		$description = 'Start Qdrant with Docker Compose, then pull and verify the pinned models in the native Ollama (scripts/002-start-localrag.ps1 -InfrastructureOnly -NativeOllama)'
	}
	Invoke-Step $Options $description { & $launcher @arguments }
}

function Get-AdventureWorksEnvironment {
	param($Options)

	$key = Get-EnvFileValue (Join-Path $Options.RepositoryRoot '.env') 'QDRANT_API_KEY'
	if (-not $key) { throw 'QDRANT_API_KEY was not found in the root .env file. Run scripts/002-start-localrag.ps1 first.' }
	return @{
		ASPNETCORE_ENVIRONMENT = 'AdventureWorks'
		DOTNET_ENVIRONMENT = 'AdventureWorks'
		VectorStore__ApiKey = $key
	}
}

function Start-HostApplication {
	param($Options, [string] $Name, [string] $DisplayName, [string] $Assembly, [string] $WorkingDirectory, [string] $Url, [string] $ReadyUri)

	if (Test-HostProcessRunning $Options $Name) {
		Write-Output "The $DisplayName is already running ($Url)."
		return
	}
	$port = ([Uri] $Url).Port
	if (-not (Test-PortFree $port)) {
		throw "Port $port is already in use. Stop the program that uses it or, for the web app, pass another port with -WebPort (the worker always uses 5081)."
	}
	Invoke-Step $Options "Start the $DisplayName on $Url (logs: docker/.cache/run)" {
		$environment = Get-AdventureWorksEnvironment $Options
		$environment.ASPNETCORE_URLS = $Url
		$dotnet = Get-CommandPath 'dotnet'
		Invoke-WithEnvironment $environment {
			Start-HostProcess $Options $Name $dotnet @($Assembly) $WorkingDirectory | Out-Null
		}
		Wait-HostProcessReady $Options $Name $ReadyUri
	}
}

function Start-TestApplications {
	param($Options)

	$workerProject = Join-Path $Options.RepositoryRoot 'src/LocalRag.Ingestion.Worker/LocalRag.Ingestion.Worker.csproj'
	$webProject = Join-Path $Options.RepositoryRoot 'src/LocalRag.Web/LocalRag.Web.csproj'
	$workerDirectory = Split-Path -Parent $workerProject
	$webDirectory = Split-Path -Parent $webProject
	$workerUrl = 'http://127.0.0.1:5081'
	$webUrl = "http://127.0.0.1:$($Options.WebPort)"

	Invoke-Step $Options 'Restore and build the worker and the web app (dotnet build)' {
		Invoke-Native 'dotnet' @('build', $workerProject, '--nologo', '-v:minimal')
		Invoke-Native 'dotnet' @('build', $webProject, '--nologo', '-v:minimal')
	}
	Invoke-Step $Options 'Create or migrate the AdventureWorks state database and the Qdrant collection (worker --init)' {
		$environment = Get-AdventureWorksEnvironment $Options
		$environment.ASPNETCORE_URLS = $workerUrl
		Invoke-WithEnvironment $environment {
			Push-Location $workerDirectory
			try { Invoke-Native 'dotnet' @('run', '--no-build', '--no-launch-profile', '--project', $workerProject, '--', '--init') }
			finally { Pop-Location }
		}
	}
	$worker = Join-Path $workerDirectory 'bin/Debug/net10.0/LocalRag.Ingestion.Worker.dll'
	$web = Join-Path $webDirectory 'bin/Debug/net10.0/LocalRag.Web.dll'
	Start-HostApplication $Options 'worker' 'ingestion worker' $worker $workerDirectory $workerUrl "$workerUrl/health/live"
	Start-HostApplication $Options 'web' 'web app' $web $webDirectory $webUrl "$webUrl/health/ready"
}

function Start-TestEnvironment {
	param($Options)

	Invoke-Step $Options 'Start the PostgreSQL container for the host-run apps (scripts/004-start-dev-postgres.ps1)' {
		& (Join-Path $Options.ScriptsDirectory '004-start-dev-postgres.ps1')
	}
	$arguments = @{ AcceptEula = $true }
	$description = 'Start the SQL Server 2022 container and restore AdventureWorks2022 (scripts/005-start-adventureworks.ps1)'
	if ($Options.Architecture -eq 'Arm64') {
		$arguments.Platform = 'linux/amd64'
		$description = 'Start the SQL Server 2022 container (linux/amd64 emulation) and restore AdventureWorks2022 (scripts/005-start-adventureworks.ps1)'
	}
	Invoke-Step $Options $description { & (Join-Path $Options.ScriptsDirectory '005-start-adventureworks.ps1') @arguments }
	Start-TestApplications $Options
}

function Get-StopCommand {
	param($Options)

	if ($Options.Os -eq 'Windows') { return '.\scripts\001-setup-machine.ps1 -Stop' }
	return 'sh ./scripts/001-setup-machine.sh --stop'
}

function Show-Summary {
	param($Options)

	Write-Output ''
	if ($Options.Mode -eq 'Test') {
		$url = "http://127.0.0.1:$($Options.WebPort)"
		Write-Output "LocalRag (AdventureWorks test profile) is running at $url (admin: $url/admin)."
		Write-Output 'In Admin, open the SQL Server schema, select tables and columns, then choose Index selection to start indexing.'
		Write-Output 'AdventureWorks2022 is on 127.0.0.1:14333 (read-only login localrag_reader; passwords are in docker/secrets).'
	}
	else {
		Write-Output 'LocalRag is running at http://127.0.0.1:8080 (admin: http://127.0.0.1:8080/admin).'
		Write-Output 'No SQL Server is connected. Add a read-only connection on the Admin page, or run this script with -Test for AdventureWorks.'
	}
	Write-Output "Stop it with: $(Get-StopCommand $Options)"
	Write-Output 'LocalRag has no sign-in. Keep this machine on a trusted network and do not load protected data.'
}

function Invoke-Setup {
	param($Options)

	Assert-SetupOptions $Options
	$suffix = ''
	if ($Options.DryRun) { $suffix = ' (dry run: nothing is changed)' }
	Write-Output "LocalRag setup: $($Options.Os) $($Options.Architecture), $($Options.Mode) mode, $($Options.OllamaMode) Ollama$suffix."
	if ($Options.Os -eq 'Windows') { Update-SessionPath }
	Write-PlatformNotes $Options

	Initialize-Docker $Options
	if ($Options.Mode -eq 'Test') { Initialize-DotNet $Options }
	if ($Options.OllamaMode -eq 'Native') { Initialize-NativeOllama $Options }
	Start-Infrastructure $Options
	if ($Options.Mode -eq 'Test') { Start-TestEnvironment $Options }

	if ($Options.DryRun) {
		Write-Output 'Dry run complete.'
		return
	}
	Show-Summary $Options
}

function Stop-LocalRag {
	param($Options)

	Invoke-Step $Options 'Stop the web app, worker and Ollama processes started by this script' {
		foreach ($name in @('web', 'worker', 'ollama')) { Stop-HostProcess $Options $name }
	}
	if (-not (Test-DockerReady)) {
		Write-Output 'Docker is not running; no containers to stop.'
		return
	}
	Invoke-Step $Options 'Stop the LocalRag containers (data and secrets are kept)' {
		foreach ($container in @('localrag-adventureworks', 'localrag-dev-postgres')) {
			if (Test-DockerContainerRunning $container) { Invoke-Native 'docker' @('stop', $container) }
		}
		$envFile = Join-Path $Options.RepositoryRoot '.env'
		if (Test-Path -LiteralPath $envFile) {
			Invoke-Native 'docker' @('compose', '--env-file', $envFile, '-f', (Join-Path $Options.DockerDirectory 'docker-compose.yml'), '-f', (Join-Path $Options.DockerDirectory 'docker-compose.override.yml'), 'stop')
		}
	}
}

if ($MyInvocation.InvocationName -eq '.') { return }

$ErrorActionPreference = 'Stop'
$setupOptions = New-SetupOptions -Os (Get-HostOs) -Architecture (Get-HostArchitecture) -RepositoryRoot (Split-Path -Parent $PSScriptRoot) `
	-TestMode:$Test -AcceptSqlEula:$AcceptSqlEula -OllamaChoice $Ollama -WebPort $WebPort -SkipInstall:$SkipInstall -DryRun:$DryRun
if ($Stop) {
	Stop-LocalRag $setupOptions
}
else {
	Invoke-Setup $setupOptions
}
