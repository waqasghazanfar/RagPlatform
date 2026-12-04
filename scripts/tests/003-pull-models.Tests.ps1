$script = Join-Path (Split-Path $PSScriptRoot -Parent) '003-pull-models.ps1'

Describe 'model provisioning' {
	BeforeEach {
		$global:ModelTags = @()
		$global:PulledModels = @()
		$global:LASTEXITCODE = 0
	}

	Describe 'shell model provisioning' {
		$unix = $env:OS -ne 'Windows_NT'
		BeforeEach {
			$global:PreviousPath = $env:PATH
			$global:PreviousTags = $env:LOCALRAG_TEST_TAGS
			$global:PreviousCompleteTags = $env:LOCALRAG_TEST_COMPLETE_TAGS
			$global:PreviousPullLog = $env:LOCALRAG_TEST_PULL_LOG
			$bin = Join-Path $TestDrive ([guid]::NewGuid().ToString('N'))
			New-Item -ItemType Directory -Path $bin | Out-Null
			$env:PATH = "$bin$([IO.Path]::PathSeparator)$env:PATH"
			$env:LOCALRAG_TEST_TAGS = Join-Path $bin 'tags.json'
			$env:LOCALRAG_TEST_COMPLETE_TAGS = Join-Path $bin 'complete.json'
			$env:LOCALRAG_TEST_PULL_LOG = Join-Path $bin 'pulls.txt'
			Set-Content -LiteralPath (Join-Path $bin 'curl') -Value "#!/bin/sh`ncat `"`$LOCALRAG_TEST_TAGS`"`n" -NoNewline
			Set-Content -LiteralPath (Join-Path $bin 'ollama') -Value "#!/bin/sh`necho `"`$2`" >> `"`$LOCALRAG_TEST_PULL_LOG`"`ncp `"`$LOCALRAG_TEST_COMPLETE_TAGS`" `"`$LOCALRAG_TEST_TAGS`"`n" -NoNewline
			if ($unix) { & chmod +x (Join-Path $bin 'curl') (Join-Path $bin 'ollama') }
			$complete = @{ models = @(
				@{ name = 'qwen3:8b'; digest = '500a1f067a9f782620b40bee6f7b0c89e17ae61f686b92c24933e4ca4b2b8b41' },
				@{ name = 'bge-m3'; digest = '7907646426070047a77226ac3e684fbbe8410524f7b4a74d02837e43f2146bab' }
			) } | ConvertTo-Json -Compress -Depth 4
			Set-Content -LiteralPath $env:LOCALRAG_TEST_COMPLETE_TAGS -Value $complete
		}
		AfterEach {
			$env:PATH = $global:PreviousPath
			$env:LOCALRAG_TEST_TAGS = $global:PreviousTags
			$env:LOCALRAG_TEST_COMPLETE_TAGS = $global:PreviousCompleteTags
			$env:LOCALRAG_TEST_PULL_LOG = $global:PreviousPullLog
		}

		It 'pulls a missing model once and skips both on rerun' -Skip:(-not $unix) {
			Set-Content -LiteralPath $env:LOCALRAG_TEST_TAGS -Value '{"models":[{"name":"qwen3:8b","digest":"500a1f067a9f782620b40bee6f7b0c89e17ae61f686b92c24933e4ca4b2b8b41"}]}'
			$shellScript = Join-Path (Split-Path $PSScriptRoot -Parent) '003-pull-models.sh'
			& /bin/sh $shellScript
			$LASTEXITCODE | Should Be 0
			& /bin/sh $shellScript
			$LASTEXITCODE | Should Be 0
			@(Get-Content -LiteralPath $env:LOCALRAG_TEST_PULL_LOG).Count | Should Be 1
			(Get-Content -LiteralPath $env:LOCALRAG_TEST_PULL_LOG -Raw).Trim() | Should Be 'bge-m3'
		}

		It 'rejects a changed model without pulling it' -Skip:(-not $unix) {
			Set-Content -LiteralPath $env:LOCALRAG_TEST_TAGS -Value '{"models":[{"name":"qwen3:8b","digest":"wrong"}]}'
			$shellScript = Join-Path (Split-Path $PSScriptRoot -Parent) '003-pull-models.sh'
			& /bin/sh $shellScript 2>$null
			$LASTEXITCODE | Should Be 1
			Test-Path -LiteralPath $env:LOCALRAG_TEST_PULL_LOG | Should Be $false
		}
	}

	function ollama { }
	function docker { }
	Mock ollama {
		$global:PulledModels += $args[1]
		$digest = if ($args[1] -eq 'qwen3:8b') { '500a1f067a9f782620b40bee6f7b0c89e17ae61f686b92c24933e4ca4b2b8b41' } else { '7907646426070047a77226ac3e684fbbe8410524f7b4a74d02837e43f2146bab' }
		$global:ModelTags += [pscustomobject] @{ name = $args[1]; digest = $digest }
		$global:LASTEXITCODE = 0
	}
	Mock Invoke-RestMethod { [pscustomobject] @{ models = $global:ModelTags } }
	Mock docker {
		$global:PulledModels += $args[4]
		$global:ModelTags += [pscustomobject] @{ name = $args[4]; digest = '7907646426070047a77226ac3e684fbbe8410524f7b4a74d02837e43f2146bab' }
		$global:LASTEXITCODE = 0
	}

	It 'pulls only a missing model and reuses both on the next run' {
		$global:ModelTags = @([pscustomobject] @{ name = 'qwen3:8b'; digest = '500a1f067a9f782620b40bee6f7b0c89e17ae61f686b92c24933e4ca4b2b8b41' })
		& $script
		& $script
		$global:PulledModels.Count | Should Be 1
		$global:PulledModels[0] | Should Be 'bge-m3'
	}

	It 'rejects a changed existing model without pulling it' {
		$global:ModelTags = @([pscustomobject] @{ name = 'qwen3:8b'; digest = 'wrong' })
		{ & $script } | Should Throw 'digest mismatch'
		$global:PulledModels.Count | Should Be 0
	}

	It 'pulls only the missing model in the container' {
		$global:ModelTags = @([pscustomobject] @{ name = 'qwen3:8b'; digest = '500a1f067a9f782620b40bee6f7b0c89e17ae61f686b92c24933e4ca4b2b8b41' })
		& $script -UseContainer
		& $script -UseContainer
		$global:PulledModels.Count | Should Be 1
		$global:PulledModels[0] | Should Be 'bge-m3'
	}
}
