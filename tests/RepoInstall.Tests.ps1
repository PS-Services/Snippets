# Run with pwsh -NoProfile -NonInteractive -File ./tests/RepoInstall.Tests.ps1.
# Every package executable and sudo are intercepted; no package changes occur.
param([string]$Repository = (Split-Path $PSScriptRoot -Parent))
$ErrorActionPreference = 'Stop'
$savedWindows = $env:IsWindows
$failures = [System.Collections.Generic.List[string]]::new()
try {
    $env:IsWindows = 'false'
    $module = Import-Module (Join-Path $Repository 'SnippetsManager.psm1') -Force -PassThru
    & $module {
        $script:Calls = [System.Collections.Generic.List[string]]::new()
        function script:Get-Command {
            param($Name, $CommandType, $ErrorAction)
            if ($Name -in @('yay', 'mise', 'pacman', 'winget', 'scoop')) {
                [pscustomobject]@{ Source = "Invoke-${Name}Fixture" }
            }
        }
        function script:Invoke-PackageFixture {
            param($Source, [object[]]$Arguments)
            $prefix = if ($script:Elevating) { 'sudo:' } else { '' }
            $script:Calls.Add("${prefix}${Source}|$($Arguments -join '|')")
            if ('search' -in $Arguments -or '-Ss' -in $Arguments) {
                $global:LASTEXITCODE = $script:SearchExitCode
                $script:SearchOutput[$Source]
            } else {
                $global:LASTEXITCODE = $script:InstallExitCode
                $script:InstallOutput
            }
        }
        function script:Invoke-yayFixture { Invoke-PackageFixture yay @($args | ForEach-Object { $_ }) }
        function script:Invoke-miseFixture { Invoke-PackageFixture mise @($args | ForEach-Object { $_ }) }
        function script:Invoke-pacmanFixture { Invoke-PackageFixture pacman @($args | ForEach-Object { $_ }) }
        function script:Invoke-wingetFixture { Invoke-PackageFixture winget @($args | ForEach-Object { $_ }) }
        function script:Invoke-scoopFixture { Invoke-PackageFixture scoop @($args | ForEach-Object { $_ }) }
        function script:sudo {
            $arguments = @($args | ForEach-Object { $_ })
            $Source = $arguments[0]
            if ($Source -ne 'Invoke-pacmanFixture') { throw "Unexpected sudo target: $Source" }
            $script:Elevating = $true
            try { & $Source $arguments[1..($arguments.Count - 1)] } finally { $script:Elevating = $false }
        }
        function script:install { throw 'Bare install must never execute' }
        function script:use { throw 'Bare use must never execute' }
        function script:-S { throw 'Bare -S must never execute' }
        function script:yay { throw 'Unresolved yay executable must never execute' }
        function script:mise { throw 'Unresolved mise executable must never execute' }
        function script:pacman { throw 'Unresolved pacman executable must never execute' }
        function script:winget { throw 'Unresolved winget executable must never execute' }
        function script:scoop { throw 'Unresolved scoop executable must never execute' }
        function script:Test-PackageManagerPresent {
            param($Code, $Store, [switch]$Interactive)
            $Code -in $script:PresentCodes
        }
        Set-Alias -Scope Script -Name yy -Value Invoke-Any
        Set-Alias -Scope Script -Name ms -Value Invoke-Any
    }
    # Exercise both real dispatcher definitions, with only host selection simulated.
    $ast = [Management.Automation.Language.Parser]::ParseFile((Join-Path $Repository 'SnippetsManager.psm1'), [ref]$null, [ref]$null)
    foreach ($functionName in @('Invoke-AllLinux', 'Invoke-All')) {
        $node = $ast.Find({ param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq $functionName }, $true)
        & $module {
            param($text)
            . ([scriptblock]::Create($text.Replace('function Invoke-All', 'function script:Invoke-All').Replace('$IsLinux', '$script:FixtureLinux')))
        } $node.Extent.Text
    }
    $cases = @(
        @{ Name='yay shortcut'; Run={ yy search node -Install }; Calls=2; Last='yay|--color|never|-S|node-lts|--noconfirm' },
        @{ Name='mise shortcut'; Run={ ms search node -Install }; Calls=2; Last='mise|install|node-lts' },
        @{ Name='yay exact selection'; Run={ yy search node -Install -Exact -Raw }; Calls=2; Last='yay|--color|never|-S|node|--noconfirm' },
        @{ Name='mise exact global selection'; Run={ ms search node -Install -Exact -Global -Raw }; Calls=2; Last='mise|use|node|--global' },
        @{ Name='mise scoped selection'; Setup={ $script:SearchOutput.mise = 'npm:@scope/tool  Scoped tool' }; Run={ ms search npm:@scope/tool -Install -Exact -Raw }; Calls=2; Last='mise|install|npm:@scope/tool' },
        @{ Name='mise additional options'; Run={ ms search node -Install -OtherParameters @('--verbose') }; Calls=2; Last='mise|install|node-lts|--verbose' },
        @{ Name='pacman elevation'; Run={ Invoke-Any search node -managerCode pm -Install -Exact -Raw }; Calls=2; Last='sudo:pacman|--color|never|-S|node|--noconfirm' },
        @{ Name='yay exact no match'; Run={ yy search absent -Install -Exact -Raw }; Calls=1 },
        @{ Name='mise exact no match'; Run={ ms search absent -Install -Exact -Raw }; Calls=1 },
        @{ Name='yay empty search'; Setup={ $script:SearchOutput.yay = @() }; Run={ yy search node -Install -Raw }; Calls=1 },
        @{ Name='mise empty search'; Setup={ $script:SearchOutput.mise = @() }; Run={ ms search node -Install -Raw }; Calls=1 },
        @{ Name='yay failed exact search'; Setup={ $script:SearchExitCode=2; $script:SearchOutput.yay='search failed' }; Run={ yy search node -Install -Exact -Raw }; Calls=1; Output='search failed' },
        @{ Name='mise failed exact search'; Setup={ $script:SearchExitCode=2; $script:SearchOutput.mise='search failed' }; Run={ ms search node -Install -Exact -Raw }; Calls=1; Output='search failed' },
        @{ Name='mise failed install'; Setup={ $script:InstallExitCode=2; $script:InstallOutput='install failed' }; Run={ ms search node -Install -Raw }; Calls=2; Mutations=1; Output='install failed' },
        @{ Name='defer AllRepos installation'; Run={ Invoke-Any search node -managerCode ms -Install -AllRepos -Raw }; Calls=1 },
        @{ Name='Linux repos single install'; Run={ Invoke-AllLinux search node -Install -Raw }; Calls=3; Last='yay|--color|never|-S|node-lts|--noconfirm' },
        @{ Name='Linux repos exact single install'; Run={ Invoke-AllLinux search node -Install -Exact -Raw }; Calls=3; Last='yay|--color|never|-S|node|--noconfirm' },
        @{ Name='Linux repos selects mise global'; Setup={ $script:SearchOutput.mise='npm:@scope/tool  Scoped tool' }; Run={ Invoke-AllLinux search npm:@scope/tool -Install -Exact -Global -Raw }; Calls=3; Last='mise|use|npm:@scope/tool|--global' },
        @{ Name='Linux repos no match'; Run={ Invoke-AllLinux search absent -Install -Exact -Raw }; Calls=2 },
        @{ Name='macOS repos global install'; Setup={ $script:FixtureLinux=$false }; Run={ Invoke-AllLinux search node -Install -Global -Raw }; Calls=2; Last='mise|use|node-lts|--global' },
        @{ Name='Windows repos global install'; Run={ Invoke-All search node -Install -Global -Raw }; Calls=2; Last='mise|use|node-lts|--global' },
        @{ Name='WinGet interactive version and store'; Run={ Invoke-Any search node -managerCode wg -Store custom -Interactive -Install -Raw }; Calls=2; Last='winget|install|OpenJS.NodeJS|--version|22.0.0|-i|-s|custom' },
        @{ Name='WinGet selected msstore'; Setup={ $script:SearchOutput.winget='Store App Store.App Unknown msstore' }; Run={ Invoke-Any search app -managerCode wg -Install -Raw }; Calls=2; Last='winget|install|Store.App|-s|msstore' },
        @{ Name='Scoop selected version and bucket'; Run={ Invoke-Any search node -managerCode scp -Store extras -Install -Raw }; Calls=2; Last='scoop|install|node@22.0.0|-bucket|extras' },
        @{ Name='Windows repos preserves WinGet instance'; Setup={ $script:PresentCodes=@('wg','ms') }; Run={ Invoke-All search node -Install -Store custom -Interactive -Raw }; Calls=3; Last='winget|install|OpenJS.NodeJS|--version|22.0.0|-i|-s|custom' },
        @{ Name='WinGet displayed suggestion unchanged'; Run={ (Invoke-Any search node -managerCode wg -Interactive -Raw).Command }; Calls=1; Output='install OpenJS.NodeJS --version 22.0.0 -i # Node' },
        @{ Name='Scoop displayed suggestion unchanged'; Run={ (Invoke-Any search node -managerCode scp -Store extras -Raw).Command }; Calls=1; Output='install node@22.0.0 -bucket extras' }
    )
    foreach ($case in $cases) {
        & $module {
            $script:Calls.Clear()
            $script:PresentCodes = @('yy', 'ms')
            $script:FixtureLinux = $true
            $script:Elevating = $false
            $script:SearchExitCode = 0
            $script:InstallExitCode = 0
            $script:InstallOutput = 'installed'
            $script:SearchOutput = @{
                yay = @('aur/node-lts 22.0.0-1 (+1 0.1)', 'extra/node 24.0.0-1')
                pacman = @('extra/node-lts 22.0.0-1', 'extra/node 24.0.0-1')
                mise = @('node-lts  LTS runtime', 'node  JavaScript runtime')
                winget = 'Node OpenJS.NodeJS 22.0.0 winget'
                scoop = (@{ name='node'; version='22.0.0' } | ConvertTo-Json -Compress)
            }
        }
        try {
            if ($case.Setup) { & $module $case.Setup }
            $output = @(& $module $case.Run) | Out-String
            $calls = @(& $module { $script:Calls.ToArray() })
            if ($calls.Count -ne $case.Calls) { throw "Expected $($case.Calls) calls, got $($calls.Count): $($calls -join '; ')" }
            $expectedMutations = if ($case.ContainsKey('Mutations')) { $case.Mutations } elseif ($case.Last) { 1 } else { 0 }
            $searches = @($calls | Where-Object { $_ -match '^[^|]+\|(?:--color\|never\|)?(?:-Ss|search)\|' })
            $mutations = @($calls | Where-Object { $_ -match '^[^|]+\|(?:--color\|never\|)?(?:-S|install|use)\|' })
            if ($mutations.Count -ne $expectedMutations -or $searches.Count -ne ($case.Calls - $expectedMutations)) {
                throw "Expected $expectedMutations mutations and $($case.Calls - $expectedMutations) searches, got $($mutations.Count) mutations and $($searches.Count) searches"
            }
            if ($case.Last -and $calls[-1] -ne $case.Last) { throw "Expected '$($case.Last)', got '$($calls[-1])'" }
            if ($case.Output -and -not $output.Contains($case.Output)) { throw "Expected output '$($case.Output)', got '$($output.Trim())'" }
            Write-Output "PASS: $($case.Name)"
        } catch {
            $failures.Add("$($case.Name): $($_.Exception.Message)")
            Write-Output "FAIL: $($failures[-1])"
        }
    }
    Write-Output "Search/install cases: $($cases.Count - $failures.Count) passed, $($failures.Count) failed, 0 skipped."
    if ($failures.Count) { throw "$($failures.Count) search/install regressions failed" }
} finally {
    $env:IsWindows = $savedWindows
    Remove-Module SnippetsManager -ErrorAction SilentlyContinue
}
