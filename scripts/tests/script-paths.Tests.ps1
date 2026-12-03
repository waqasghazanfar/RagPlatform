$scriptsDirectory = Split-Path $PSScriptRoot -Parent
$repositoryRoot = Split-Path $scriptsDirectory -Parent
$dockerDirectory = Join-Path $repositoryRoot 'docker'

# Created by the scripts at run time: they may not exist yet, but must resolve to exactly these locations.
$generatedLocations = @(
	(Join-Path $repositoryRoot '.env'),
	(Join-Path $dockerDirectory 'secrets'),
	(Join-Path $dockerDirectory '.cache')
)

function Test-IsGeneratedLocation($path) {
	$full = [IO.Path]::GetFullPath($path).TrimEnd('\', '/')
	foreach ($location in $generatedLocations) {
		$root = [IO.Path]::GetFullPath($location).TrimEnd('\', '/')
		if ($full -eq $root -or $full.StartsWith($root + [IO.Path]::DirectorySeparatorChar)) { return $true }
	}
	return $false
}

# Evaluates the top-level `$name = Join-Path ...` / `Split-Path ...` assignments of a script, as if it ran from its own folder.
function Get-ScriptPathAssignments($scriptPath) {
	$ast = [System.Management.Automation.Language.Parser]::ParseFile($scriptPath, [ref] $null, [ref] $null)
	$variables = @{ PSScriptRoot = (Split-Path $scriptPath -Parent) }
	foreach ($statement in $ast.EndBlock.Statements) {
		if ($statement -isnot [System.Management.Automation.Language.AssignmentStatementAst]) { continue }
		if ($statement.Left -isnot [System.Management.Automation.Language.VariableExpressionAst]) { continue }
		$expression = $statement.Right.Extent.Text
		if ($expression -notmatch '^(Join-Path|Split-Path)\s') { continue }
		try {
			$evaluate = [scriptblock]::Create('param($v) foreach ($k in $v.Keys) { Set-Variable -Name $k -Value $v[$k] }; ' + $expression)
			$value = [string] (& $evaluate $variables)
		}
		catch { continue }
		$name = $statement.Left.VariablePath.UserPath
		$variables[$name] = $value
		if ($value.StartsWith($repositoryRoot)) {
			[pscustomobject] @{ Script = (Split-Path $scriptPath -Leaf); Variable = $name; Path = $value }
		}
	}
}

function Get-RepositoryTextFiles {
	$files = @(Get-Item (Join-Path $repositoryRoot 'README.md'))
	$files += @(Get-ChildItem (Join-Path $repositoryRoot '.github') -Recurse -File)
	$files += @(Get-ChildItem (Join-Path $repositoryRoot 'docs') -Recurse -File -Filter *.md)
	$files += @(Get-ChildItem $dockerDirectory -File)
	$files += @(Get-ChildItem $scriptsDirectory -Recurse -File)
	$files += @(Get-ChildItem (Join-Path $repositoryRoot 'tests') -Recurse -File -Filter *.cs | Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' })
	$files | Where-Object { $_.FullName -ne $PSCommandPath }
}

Describe 'Script locations' {
	$scripts = @(Get-ChildItem $scriptsDirectory -Filter *.ps1)

	It 'finds the scripts' {
		$scripts.Count | Should BeGreaterThan 10
	}

	It 'resolves every path a script builds to an existing item or to a generated location under docker/' {
		$broken = @()
		foreach ($script in $scripts) {
			foreach ($assignment in @(Get-ScriptPathAssignments $script.FullName)) {
				if (-not (Test-Path -LiteralPath $assignment.Path) -and -not (Test-IsGeneratedLocation $assignment.Path)) {
					$broken += "$($assignment.Script): `$$($assignment.Variable) -> $($assignment.Path)"
				}
			}
		}
		($broken -join "`n") | Should BeNullOrEmpty
	}

	It 'keeps Compose files, secrets and the cache in docker/, never next to the scripts' {
		$wrong = @()
		foreach ($script in $scripts) {
			$text = Get-Content -LiteralPath $script.FullName -Raw
			if ($text -match "Join-Path\s+\(?\s*\`$PSScriptRoot\s+['""](secrets|\.cache|docker-compose|Dockerfile|Caddyfile)") {
				$wrong += "$($script.Name): $($Matches[0])"
			}
		}
		($wrong -join "`n") | Should BeNullOrEmpty
	}

	It 'only calls sibling scripts and assets that exist' {
		$missing = @()
		foreach ($script in $scripts) {
			$text = Get-Content -LiteralPath $script.FullName -Raw
			foreach ($match in [regex]::Matches($text, "Join-Path\s+\`$PSScriptRoot\s+['""]([^'""]+\.(?:ps1|sh|sql))['""]")) {
				if (-not (Test-Path -LiteralPath (Join-Path $scriptsDirectory $match.Groups[1].Value))) { $missing += "$($script.Name): $($match.Groups[1].Value)" }
			}
		}
		($missing -join "`n") | Should BeNullOrEmpty
	}

	It 'keeps scripts out of docker/ and tests/' {
		$stray = @()
		$stray += Get-ChildItem $dockerDirectory -Recurse -File -Include *.ps1, *.sh, *.sql | Where-Object { $_.FullName -notmatch '[\\/](\.cache|secrets)[\\/]' }
		$stray += Get-ChildItem (Join-Path $repositoryRoot 'tests') -Recurse -File -Include *.ps1, *.sh | Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' }
		(@($stray | ForEach-Object { $_.FullName }) -join "`n") | Should BeNullOrEmpty
	}
}

Describe 'Script references in documentation and code' {
	$files = @(Get-RepositoryTextFiles)
	$movedScripts = 'pull-models|setup-machine|start-adventureworks|start-demo|start-dev-postgres|start-localrag|start-ollama-gpu|stop-demo|verify-ollama-device'
	$stalePattern = "docker[\\/]($movedScripts|adventureworks[\\/])|(?<!scripts[\\/])tests[\\/](run-|setup-machine|start-localrag|start-ollama-gpu|verify-ollama-device)"

	It 'has no reference to the former locations of the scripts' {
		$stale = @()
		foreach ($file in $files) {
			$line = 0
			foreach ($text in (Get-Content -LiteralPath $file.FullName)) {
				$line++
				if ($text -match $stalePattern) { $stale += "$($file.FullName.Substring($repositoryRoot.Length + 1)):$line  $($Matches[0])" }
			}
		}
		($stale -join "`n") | Should BeNullOrEmpty
	}

	It 'only mentions scripts/... files that exist' {
		$missing = @()
		foreach ($file in $files) {
			$text = Get-Content -LiteralPath $file.FullName -Raw
			if (-not $text) { continue }
			foreach ($match in [regex]::Matches($text, 'scripts[\\/](?:(?:tests|adventureworks)[\\/])?[A-Za-z0-9._-]+\.(?:ps1|sh|sql)\b')) {
				if (-not (Test-Path -LiteralPath (Join-Path $repositoryRoot $match.Value))) {
					$missing += "$($file.FullName.Substring($repositoryRoot.Length + 1)): $($match.Value)"
				}
			}
		}
		($missing -join "`n") | Should BeNullOrEmpty
	}

	It 'documents every script in docs/scripts.md' {
		$documentPath = Join-Path (Join-Path $repositoryRoot 'docs') 'scripts.md'
		Test-Path -LiteralPath $documentPath | Should Be $true
		$document = Get-Content -LiteralPath $documentPath -Raw
		$undocumented = @(Get-ChildItem $scriptsDirectory -File | Where-Object { $document -notmatch [regex]::Escape($_.Name) } | ForEach-Object { $_.Name })
		$undocumented += @(Get-ChildItem $scriptsDirectory -Recurse -File -Filter *.Tests.ps1 | Where-Object { $document -notmatch [regex]::Escape($_.Name) } | ForEach-Object { $_.Name })
		($undocumented -join ', ') | Should BeNullOrEmpty
	}
}
